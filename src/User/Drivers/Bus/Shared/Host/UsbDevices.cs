#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Drivers.Usb.Host
{
    /// <summary>
    /// The devices of one controller (#82), on its own ports and behind hubs: it has each given a slot and an address, configures it, reports its
    /// interfaces, and takes all of that back. Everything here runs on the controller's worker. A device's word is not trusted, nor is a
    /// hub driver's: neither can reach another device, or keep the controller from the rest.
    /// </summary>
    internal sealed class UsbDevices : IUsbBus
    {
        private const uint DeviceDescriptor = 1;
        private const uint StringDescriptor = 3;
        private const int SerialAt = 16;                            // of the string, in the device descriptor
        private const int MaxStringBytes = 255;
        private const uint ConfigurationDescriptor = 2;
        private const int DeviceDescriptorBytes = 18;
        private const int MaxConfigurationBytes = 4096;
        private const int MaxConfigurations = 8;
        private const uint MostSuperHubPorts = 15;                  // the most of a USB 3 hub
        private const uint MostHubPorts = 127;
        private const int BulkType = 2;

        private readonly IUsbController _controller;
        private readonly IUsbHost _host;
        private readonly DmaPages _pages;
        private readonly UsbDevice?[] _slots;
        private readonly List<UsbDevice> _lost = new List<UsbDevice>();
        private readonly List<Asker> _asking = new List<Asker>();   // for the address
        private UsbSession? _reserving;
        private uint _reservedPort;
        private ulong _reservedUntil;

        /// <param name="slots">How many are used, numbered from 1.</param>
        public UsbDevices(IUsbController controller, IUsbHost host, DmaPages pages, int slots)
        {
            _controller = controller;
            _host = host;
            _pages = pages;
            _slots = new UsbDevice?[slots + 1];
            Transfers = new UsbTransfers(pages, controller, pipe => controller.Later(() => Recover(pipe)));
        }

        public UsbTransfers Transfers { get; }

        public int SlotCount => _slots.Length - 1;

        /// <summary>A hub's driver is resetting a port: no other device may be without an address now.</summary>
        public bool IsReserved => _reserving != null;

        /// <summary>Null when there is none, or none any more.</summary>
        public UsbDevice? Find(uint slot) => slot != 0 && slot < (uint)_slots.Length ? _slots[slot] : null;

        /// <summary>The controller was reset and has no device any more, nor any memory; or it is not used any more.</summary>
        public void Forget()
        {
            for (var i = 1; i < _slots.Length; i++)
            {
                if (_slots[i] is { } device)
                    End(device);
            }

            while (_lost.Count != 0)
                End(_lost[0]);
            _reserving = null;
            _asking.Clear();
            _controller.Forget();
        }

        private void End(UsbDevice device)
        {
            Leave(device);
            Free(device);
        }

        /// <summary>Before the machine sleeps (#109), while they still answer: what they are known by afterwards.</summary>
        public void Remember()
        {
            for (var i = 1; i < _slots.Length && !_controller.IsBroken; i++)
            {
                if (_slots[i] is { IsGone: false, Serial: null } device && device.Identity.Length != 0 && _controller.Wake(device))
                    device.Serial = ReadSerial(device);
            }
        }

        /// <summary>The controller was reset, and the devices lost their power: each waits to be found again. No session ends.</summary>
        public void Lose()
        {
            for (var i = 1; i < _slots.Length; i++)
            {
                if (_slots[i] is { } device)
                    Lose(device);
            }

            // Whoever has or waits for the address starts over, as its hub does.
            foreach (var each in _asking)
                each.Hub.HubEnded(each.Client, Status.TimedOut);
            _asking.Clear();
            _reserving = null;
            _controller.Forget();
        }

        /// <summary>
        /// What is on a port that had <paramref name="device"/> before the machine slept, and has just been reset: brings it up again under the same
        /// sessions. <see cref="Status.DeviceError"/> when it is another one; it is then to be released.
        /// </summary>
        public Status Return(UsbDevice device, UsbSpeed speed)
        {
            if (speed != device.Speed || device.Configuration == null)
                return Status.DeviceError;
            var status = SetUpAgain(device, speed);
            if (status == Status.Ok)
            {
                _host.Log("port " + device.Name + ": the device is back");
            }
            else if (device.Slot != 0 && !_controller.IsBroken)
            {
                _controller.Leave(device);
                Lose(device);
            }

            return status;
        }

        private void Lose(UsbDevice device)
        {
            foreach (var pipe in device.Pipes)
            {
                if (pipe != null)
                    Transfers.Lose(pipe);
            }

            _slots[device.Slot] = null;
            device.Slot = 0;
            device.IsAsleep = false;
            device.IsLost = true;
            _lost.Add(device);
        }

        private Status SetUpAgain(UsbDevice device, UsbSpeed speed)
        {
            var status = Enter(device);
            if (status != Status.Ok)
                return status;
            _lost.Remove(device);
            device.UsedAt = _host.Milliseconds;
            foreach (var each in device.Pipes)
            {
                if (each != null)
                    each.Slot = device.Slot;
            }

            var pipe = device.Pipes[UsbPipe.DefaultIndex]!;
            pipe.PacketBytes = FirstPacketBytes(speed);
            pipe.IsForBus = true;
            pipe.IsAsleep = false;
            status = _controller.Address(device);
            var before = device.Identity;
            if (status == Status.Ok)
                status = Describe(device);
            if (status == Status.Ok && !device.Identity.AsSpan().SequenceEqual(before))
                status = Status.DeviceError;
            if (status == Status.Ok && device.Serial is { Length: not 0 } serial && !ReadSerial(device).AsSpan().SequenceEqual(serial))
                status = Status.DeviceError;
            UsbConfiguration? said = null;
            if (status == Status.Ok)
                status = ReadConfiguration(device, device.Configuration!.Index, out said);
            if (status == Status.Ok && !said!.Descriptors.AsSpan().SequenceEqual(device.Configuration!.Descriptors))
                status = Status.DeviceError;
            if (status == Status.Ok)
                status = Configure(device);
            if (status != Status.Ok)
                return status;
            device.IsLost = false;
            pipe.IsForBus = false;
            foreach (var each in device.Pipes)
            {
                if (each == null)
                    continue;
                each.IsAsleep = false;
                Transfers.Start(each);
            }

            return Status.Ok;
        }

        // Empty when it has none, or does not say.
        private byte[] ReadSerial(UsbDevice device)
        {
            var index = (uint)device.Identity[SerialAt];
            // The languages first.
            if (index == 0 || ReadDescriptor(device, StringDescriptor << 8, MaxStringBytes, 0, out var said) != Status.Ok || said.Length < 4)
                return new byte[0];
            var language = (uint)(said[2] | said[3] << 8);
            return ReadDescriptor(device, StringDescriptor << 8 | index, MaxStringBytes, language, out said) == Status.Ok ? said : new byte[0];
        }

        /// <summary>A driver that keeps the address for too long does not get to use it.</summary>
        public void CheckReservation()
        {
            if (_reserving != null && _host.Milliseconds >= _reservedUntil)
                TurnOff(_reserving);
        }

        /// <summary>Those that nothing was asked of for long are suspended.</summary>
        public void LookForIdle()
        {
            for (var i = 1; i < _slots.Length && !_controller.IsBroken; i++)
            {
                if (_slots[i] is { IsGone: false } device)
                    _controller.LookForIdle(device);
            }
        }

        /// <summary>Brings up what is on a port that has just been reset, or has a USB 3 device (xHCI 1.2c §4.3).</summary>
        public Status Attach(RootPort root, UsbDevice? hub, uint port, UsbSpeed speed, out UsbDevice? device)
        {
            var status = Address(root, hub, port, speed, out device);
            if (status == Status.Ok)
                status = Describe(device!);
            if (status == Status.Ok)
                status = Begin(device!);
            if (status == Status.Ok || device == null)
                return status;
            Release(device);
            device = null;
            return status;
        }

        /// <summary>It is gone, or not wanted: what is behind it goes first, then its interfaces, then its slot.</summary>
        public void Release(UsbDevice device)
        {
            ReleaseBehind(device);
            if (device.Slot == 0)
            {
                End(device);
                return;
            }

            Leave(device);
            // Otherwise it still has the memory: Forget does the rest.
            if (_controller.IsBroken || !_controller.Leave(device))
                return;
            Free(device);
        }

        public void Post(Action what) => _controller.Post(what);

        public void Submit(UsbSession session, byte endpoint, UsbTransfer transfer)
        {
            _controller.Use(session.Device);
            Transfers.Submit(PipeOf(session, endpoint), transfer);
        }

        public void Restart(UsbSession session)
        {
            _controller.Use(session.Device);
            Transfers.GiveUp(session.Device.Pipes[UsbPipe.DefaultIndex]!, session);
            foreach (var endpoint in session.Interface.Endpoints)
            {
                Transfers.Restart(PipeOf(session, endpoint.Address));
            }

            if (session.Device.HubPorts == 0)
                return;
            _controller.Later(() =>
            {
                ReleaseBehind(session.Device);
                TurnOff(session);
            });
        }

        public void GiveUp(UsbSession session, byte endpoint)
        {
            _controller.Use(session.Device);
            Transfers.GiveUp(PipeOf(session, endpoint), session);
        }

        public void ClearHalt(UsbSession session, byte endpoint)
        {
            _controller.Use(session.Device);
            Transfers.ClearHalt(PipeOf(session, endpoint));
        }

        public void SetHub(UsbSession session, ulong client, uint ports, uint thinkTime) => Later(session, client, () =>
        {
            var device = session.Device;
            if (ports == 0 || ports > (device.Speed >= UsbSpeed.Super ? MostSuperHubPorts : MostHubPorts) || thinkTime > 3)
                return Status.InvalidArgument;
            if (device.Depth == UsbDevice.MostHubs)
                return Status.NotImplemented;
            device.HubPorts = ports;
            device.ThinkTime = thinkTime;
            var status = _controller.SetHub(device);
            if (status != Status.Ok)
                device.HubPorts = 0;
            return status;
        });

        public void ReserveAddress(UsbSession session, ulong client, uint port) => _controller.Later(() =>
        {
            if (!IsPort(session.Device, port) || session.Device.IsLost)
            {
                session.HubEnded(client, session.Device.IsLost ? Status.TimedOut : Status.InvalidArgument);
                return;
            }

            // It may have it already, for another port.
            TurnOff(session);
            _asking.Add(new Asker(session, client, port));
            Reserve();
        });

        public void AttachPort(UsbSession session, ulong client, uint port, UsbSpeed speed) => Later(session, client, () =>
        {
            var hub = session.Device;
            if (!IsPort(hub, port) || _reserving != session || _reservedPort != port || !CanHave(hub, speed))
                return Status.InvalidArgument;
            if (hub.Children.Find(each => each.Port == port) is { IsLost: true } lost)
            {
                var found = Return(lost, speed);
                if (found == Status.Ok)
                {
                    GiveAddressBack(session);
                    return found;
                }

                // Another device, which is a new one once its port has been reset again.
                _host.Log("port " + hub.Name + "." + port + ": the device is gone");
                Release(lost);
                TurnOff(session);
                return found;
            }

            ReleaseOn(hub, port);
            var status = _controller.IsBroken ? Status.DeviceRemoved : Attach(hub.Root, hub, port, speed, out _);
            if (status != Status.Ok && status != Status.DeviceRemoved)
                _host.Log("port " + hub.Name + "." + port + ": the device does not work: " + ((ulong)status).ToString());
            if (status == Status.Ok)
                GiveAddressBack(session);
            else
                TurnOff(session);
            return status;
        });

        public void DetachPort(UsbSession session, ulong client, uint port) => Later(session, client, () =>
        {
            var hub = session.Device;
            if (!IsPort(hub, port))
                return Status.InvalidArgument;
            if (ReleaseOn(hub, port))
                _host.Log("port " + hub.Name + "." + port + ": the device is gone");
            TurnOff(session);
            return Status.Ok;
        });

        private static bool IsPort(UsbDevice hub, uint port) => port != 0 && port <= hub.HubPorts && !hub.IsGone;

        private static bool CanHave(UsbDevice hub, UsbSpeed speed) => hub.Speed switch
        {
            UsbSpeed.Full => speed is UsbSpeed.Low or UsbSpeed.Full,
            UsbSpeed.High => speed is UsbSpeed.Low or UsbSpeed.Full or UsbSpeed.High,
            >= UsbSpeed.Super => speed == UsbSpeed.Super,
            _ => false,
        };

        private void ReleaseBehind(UsbDevice hub)
        {
            foreach (var each in hub.Children.ToArray())
                Release(each);
        }

        private bool ReleaseOn(UsbDevice hub, uint port)
        {
            var there = hub.Children.Find(each => each.Port == port);
            if (there != null)
                Release(there);
            return there != null;
        }

        private void Later(UsbSession session, ulong client, Func<Status> what) => _controller.Later(() => session.HubEnded(client, session.Device.IsGone ? Status.DeviceRemoved : session.Device.IsLost ? Status.TimedOut : what()));

        private void Reserve()
        {
            if (_reserving != null || _asking.Count == 0)
                return;
            var next = _asking[0];
            _asking.RemoveAt(0);
            _reserving = next.Hub;
            _reservedPort = next.Port;
            _reservedUntil = _host.Milliseconds + IUsbInterface.AddressMilliseconds;
            next.Hub.HubEnded(next.Client, Status.Ok);
        }

        // The address is given back, and what is on the port may have been reset and answer to it: it must not do that in another's place. A
        // USB 3 port has no such trouble, since those are found by their route.
        private void TurnOff(UsbSession hub)
        {
            if (_reserving == hub && !hub.Device.IsGone && !hub.Device.IsLost && hub.Device.Speed < UsbSpeed.Super && !_controller.IsBroken)
                Request(hub.Device, UsbTransfer.OwnRequest(UsbRequest.Of(UsbRequest.ToHubPort, UsbRequest.ClearFeature, UsbRequest.PortEnable, _reservedPort, 0)));
            GiveAddressBack(hub);
        }

        // Also takes back that it asked.
        private void GiveAddressBack(UsbSession hub)
        {
            _asking.RemoveAll(each => each.Hub == hub);
            if (_reserving != hub)
                return;
            _reserving = null;
            Reserve();
            if (_reserving == null)
                _controller.LookAtPostponed();
        }

        private static UsbPipe PipeOf(UsbSession session, byte endpoint)
        {
            var index = UsbPipe.DefaultIndex;
            foreach (var each in session.Interface.Endpoints)
                index = endpoint != 0 && each.Address == endpoint ? each.Index : index;
            return session.Device.Pipes[index]!;
        }

        private Status Address(RootPort root, UsbDevice? hub, uint port, UsbSpeed speed, out UsbDevice? device)
        {
            device = null;
            var made = new UsbDevice(root, hub, port, speed) { UsedAt = _host.Milliseconds };
            var status = Enter(made);
            if (status != Status.Ok)
                return status;
            device = made;
            hub?.Children.Add(device);
            device.Pipes[UsbPipe.DefaultIndex]!.PacketBytes = FirstPacketBytes(speed);
            return _controller.Address(device);
        }

        // The number that the controller chose is not trusted.
        private Status Enter(UsbDevice device)
        {
            var status = _controller.Enter(device);
            if (status != Status.Ok)
                return status;
            if (device.Slot != 0 && device.Slot < (uint)_slots.Length && _slots[device.Slot] == null)
            {
                _slots[device.Slot] = device;
                return Status.Ok;
            }

            _controller.IsBroken = true;
            device.Slot = 0;
            // One that was lost keeps its own.
            if (!device.IsLost)
                GivePages(device);
            return Status.DeviceError;
        }

        private static int FirstPacketBytes(UsbSpeed speed) => speed switch
        {
            UsbSpeed.Low or UsbSpeed.Full => 8,
            UsbSpeed.High => 64,
            _ => 512,
        };

        private Status Describe(UsbDevice device)
        {
            Status status;
            byte[] said;
            var pipe = device.Pipes[UsbPipe.DefaultIndex]!;
            if (device.Speed == UsbSpeed.Full)
            {
                // Only the device knows how large its packets are, and says so in the first one.
                status = ReadDeviceDescriptor(device, 8, out said);
                if (status != Status.Ok)
                    return status;
                if (said[7] is not (8 or 16 or 32 or 64))
                    return Status.DeviceError;
                if (said[7] != pipe.PacketBytes)
                {
                    pipe.PacketBytes = said[7];
                    status = _controller.UpdateDefault(device);
                    if (status != Status.Ok)
                        return status;
                }
            }

            status = ReadDeviceDescriptor(device, DeviceDescriptorBytes, out said);
            if (status != Status.Ok)
                return status;
            device.Identity = said;
            return Status.Ok;
        }

        private static string Hex(uint value, int digits)
        {
            const string Digits = "0123456789abcdef";
            var text = new char[digits];
            for (var i = digits - 1; i >= 0; i--, value >>= 4)
                text[i] = Digits[(int)(value & 0xF)];
            return new string(text);
        }

        private Status ReadDeviceDescriptor(UsbDevice device, int bytes, out byte[] said)
        {
            var status = ReadDescriptor(device, DeviceDescriptor << 8, bytes, 0, out said);
            if (status != Status.Ok)
                return status;
            return said.Length == bytes && said[0] == DeviceDescriptorBytes && said[1] == DeviceDescriptor ? Status.Ok : Status.DeviceError;
        }

        private Status ReadDescriptor(UsbDevice device, uint which, int bytes, uint index, out byte[] said)
        {
            var transfer = UsbTransfer.OwnRequest(UsbRequest.Of(UsbRequest.FromDevice, UsbRequest.GetDescriptor, which, index, bytes));
            var status = Request(device, transfer);
            said = transfer.Data.AsSpan(0, status == Status.Ok ? transfer.Moved : 0).ToArray();
            return status;
        }

        /// <summary>One of the driver's own, waited for. Not in the middle of another.</summary>
        public Status Request(UsbDevice device, UsbTransfer transfer)
        {
            var pipe = device.Pipes[UsbPipe.DefaultIndex]!;
            Recover(pipe);
            Transfers.Submit(pipe, transfer);
            var status = _controller.WaitFor(() => transfer.HasEnded);
            if (status == Status.Ok)
                return transfer.Result;
            Transfers.GiveUp(pipe, null);
            Recover(pipe);
            return status;
        }

        // The first that is for everybody, or else the first.
        private Status Choose(UsbDevice device, int configurations, out UsbConfiguration? chosen)
        {
            var status = ReadConfiguration(device, 0, out chosen);
            for (var i = 1; status == Status.Ok && chosen!.IsMakersOwn && i < configurations && i < MaxConfigurations; i++)
            {
                // One that cannot be read is no reason to do without the first.
                if (ReadConfiguration(device, i, out var other) == Status.Ok && !other!.IsMakersOwn)
                    chosen = other;
            }

            return status;
        }

        private Status ReadConfiguration(UsbDevice device, int index, out UsbConfiguration? configuration)
        {
            configuration = null;
            var which = (ConfigurationDescriptor << 8) + (uint)index;
            var status = ReadDescriptor(device, which, UsbConfiguration.HeadBytes, 0, out var said);
            if (status != Status.Ok)
                return status;
            var bytes = UsbConfiguration.TotalBytes(said);
            if (bytes == 0)
                return Status.DeviceError;
            if (bytes > MaxConfigurationBytes)
                return Status.NotImplemented;
            status = ReadDescriptor(device, which, bytes, 0, out said);
            if (status != Status.Ok)
                return status;
            configuration = UsbConfiguration.Read(said, device.Speed);
            if (configuration == null)
                return Status.DeviceError;
            configuration.Index = index;
            configuration.Descriptors = said;
            return Status.Ok;
        }

        // With all the endpoints of its interfaces.
        private Status Begin(UsbDevice device)
        {
            var said = device.Identity;
            var vendor = (uint)(said[8] | said[9] << 8);
            var product = (uint)(said[10] | said[11] << 8);
            var status = Choose(device, said[17], out var configuration);
            if (status != Status.Ok)
                return status;
            device.Configuration = configuration;
            foreach (var own in configuration!.Interfaces)
            {
                foreach (var endpoint in own.Endpoints)
                {
                    var pipe = _controller.Open(device, endpoint);
                    if (pipe == null)
                        return Status.QuotaExceeded;
                    device.Pipes[endpoint.Index] = pipe;
                }
            }

            status = Configure(device);
            if (status != Status.Ok)
                return status;
            _host.Log("port " + device.Name + ": " + Hex(vendor, 4) + ":" + Hex(product, 4) + ", " + (device.Speed switch
            {
                UsbSpeed.Full => "full",
                UsbSpeed.Low => "low",
                UsbSpeed.High => "high",
                UsbSpeed.Super => "super",
                _ => "super-plus",
            }) + " speed");
            Report(device, configuration, vendor, product);
            return Status.Ok;
        }

        // The controller first: it says when there is no room on the bus (§4.6.6).
        private Status Configure(UsbDevice device)
        {
            var status = _controller.Configure(device);
            return status == Status.Ok ? Request(device, UsbTransfer.OwnRequest(UsbRequest.Of(0, UsbRequest.SetConfiguration, device.Configuration!.Value, 0, 0))) : status;
        }

        private void Report(UsbDevice device, UsbConfiguration configuration, uint vendor, uint product)
        {
            foreach (var own in configuration.Interfaces)
            {
                var session = new UsbSession(this, device, own, configuration.Interfaces.Count == 1);
                var keys = "usb:" + Hex(vendor, 4) + ":" + Hex(product, 4) + "\nusb-class:" + Hex(own.Class, 2) + ":" + Hex(own.Subclass, 2) + ":" + Hex(own.Protocol, 2);
                var status = _host.Report(keys, session, out var child);
                if (status != Status.Ok)
                {
                    _host.Log("port " + device.Name + ": could not report interface " + own.Number + ": " + ((ulong)status).ToString());
                    session.Remove();
                    continue;
                }

                session.Child = child;
                device.Sessions.Add(session);
            }
        }

        // Its drivers lose it, and the controller gets nothing more for it.
        private void Leave(UsbDevice device)
        {
            device.IsGone = true;
            foreach (var session in device.Sessions)
            {
                session.Remove();
                _host.Remove(session.Child);
                GiveAddressBack(session);
            }

            device.Sessions.Clear();
            foreach (var pipe in device.Pipes)
            {
                if (pipe == null)
                    continue;
                pipe.IsGone = true;
                Transfers.EndWaiting(pipe, Status.DeviceRemoved);
            }
        }

        // The controller has nothing of it any more.
        private void Free(UsbDevice device)
        {
            foreach (var pipe in device.Pipes)
            {
                if (pipe != null)
                    Transfers.EndActive(pipe, Status.DeviceRemoved);
            }

            GivePages(device);
            if (device.Slot != 0)
                _slots[device.Slot] = null;
            _lost.Remove(device);
            device.Hub?.Children.Remove(device);
            if (device.Root.Device == device)
                device.Root.Device = null;
        }

        private void GivePages(UsbDevice device)
        {
            foreach (var page in device.Pages)
                _pages.Give(page);
            device.Pages.Clear();
        }

        /// <summary>
        /// Stops a pipe after an error, or because something in it was given up, and starts it again with nothing in it.
        /// Its driver's <see cref="IUsbInterface.ClearHalt"/> has the device start afresh too.
        /// </summary>
        private void Recover(UsbPipe pipe)
        {
            if (!pipe.IsRecovering || pipe.IsGone || _controller.IsBroken)
                return;
            if (pipe.Slot == 0)
            {
                // Lost, and so both sides start afresh in any case.
                pipe.IsRecovering = pipe.IsClearing = pipe.IsRestarting = false;
                return;
            }

            var device = _slots[pipe.Slot]!;
            if (!_controller.Wake(device))
                return;
            if (!_controller.Halt(pipe))
                return;
            var isBusy = pipe.IsHalted || pipe.Active.Count != 0;
            Transfers.EndActive(pipe, Status.TimedOut);
            var wasHalted = pipe.IsHalted;
            pipe.IsHalted = false;
            if (isBusy)
                ClearTranslator(device, pipe);
            var isClearing = pipe.IsClearing || (pipe.IsRestarting && wasHalted);
            pipe.IsClearing = pipe.IsRestarting = false;
            var status = _controller.Continue(pipe, isClearing);
            if (isClearing)
            {
                if (status == Status.Ok)
                    status = Request(device, UsbTransfer.OwnRequest(UsbRequest.Of(UsbRequest.ToEndpoint, UsbRequest.ClearFeature, UsbRequest.EndpointHalt, pipe.Endpoint!.Address, 0)));
                // Some refuse, and work all the same. If it is still halted, the next transfer says so.
                if (status == Status.DeviceError)
                    status = Status.Ok;
            }

            pipe.IsRecovering = false;
            if (pipe.IsClearing)
            {
                // Asked for once more in the meantime.
                pipe.IsClearing = false;
                Transfers.ClearHalt(pipe);
            }
            else if (pipe.IsRestarting && status == Status.Ok)
            {
                Transfers.Restart(pipe);
            }
            else if (status != Status.Ok)
            {
                pipe.Refusal = Status.TimedOut;
                Transfers.EndWaiting(pipe, Status.TimedOut);
            }

            Transfers.Start(pipe);
        }

        // A fast hub may still hold what a slower device behind it was asked (USB 2.0 §11.24.2.3). It need not, so what it answers does not matter.
        private void ClearTranslator(UsbDevice device, UsbPipe pipe)
        {
            if (device.Translator == null || pipe.Endpoint is { IsInterrupt: true })
                return;
            var address = _controller.AddressOf(device);
            var value = (uint)(pipe.Endpoint?.Address & 0xF ?? 0) | address << 4 | (pipe.Endpoint == null ? 0 : BulkType << 11 | (pipe.Endpoint.IsIn ? 1u << 15 : 0));
            Request(device.Translator, UsbTransfer.OwnRequest(UsbRequest.Of(UsbRequest.ToHubPort, UsbRequest.ClearTtBuffer, value, 1, 0)));
        }

        /// <summary>A hub's driver that waits for the address.</summary>
        private readonly struct Asker
        {
            public Asker(UsbSession hub, ulong client, uint port)
            {
                Hub = hub;
                Client = client;
                Port = port;
            }

            public UsbSession Hub { get; }

            public ulong Client { get; }

            public uint Port { get; }
        }
    }
}
