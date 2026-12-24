#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Interfaces;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>
    /// The fans of thermal zones (#67; ACPI 6.x, "_ALx", "Power Resource"): one runs while any zone wants it at any level. What was wanted is
    /// not known after a restart of the subsystem, so each fan is set at its first request, whatever it did before.
    /// </summary>
    internal sealed class Fans
    {
        private const int MostElements = 32;

        private readonly AmlInterpreter _interpreter;
        private readonly DeviceReader _reader;
        private readonly Action<string> _log;
        private readonly List<Fan> _fans = new List<Fan>();

        public Fans(AmlInterpreter interpreter, Action<string> log)
        {
            _interpreter = interpreter;
            _reader = new DeviceReader(interpreter);
            _log = log;
        }

        /// <summary><see cref="Status.WrongType"/> when a fan could not be set; it is tried again at the next request.</summary>
        public Status Want(AmlNode zone, byte level, bool on)
        {
            if (level >= AcpiObjects.FanLevels)
                return Status.InvalidArgument;
            var name = "_AL" + ((ulong)level).ToString();
            if (zone.Find(name) == null)
                return Status.NotFound;
            var isDone = true;
            foreach (var node in Named(zone, name))
            {
                var fan = Get(node);
                fan.Wants.RemoveAll(want => want.Zone == zone && want.Level == level);
                if (on)
                    fan.Wants.Add(new Wish(zone, level));
                isDone &= Set(fan);
            }

            return isDone ? Status.Ok : Status.WrongType;
        }

        private bool Set(Fan fan)
        {
            var isWanted = fan.Wants.Count != 0;
            if (fan.State == (isWanted ? FanState.On : FanState.Off))
                return true;
            var resources = Named(fan.Node, "_PR0");
            var isDone = true;
            if (isWanted)
            {
                foreach (var resource in resources)
                    isDone &= Run(resource, "_ON_");
                isDone &= Run(fan.Node, "_PS0");
            }
            else
            {
                isDone = Run(fan.Node, "_PS3");
                for (var i = resources.Count - 1; i >= 0; i--)
                    isDone &= IsNeeded(resources[i], fan) || Run(resources[i], "_OFF");
            }

            fan.State = !isDone ? FanState.Unknown : isWanted ? FanState.On : FanState.Off;
            if (isDone)
                _log(fan.Node + (isWanted ? " runs" : " stands"));
            return isDone;
        }

        // Whether another device has the resource too: a fan that is not known to be off, or anything that is no fan, whose power is not ours to cut.
        private bool IsNeeded(AmlNode resource, Fan fan)
        {
            var pending = new List<AmlNode> { _interpreter.Names.Root };
            for (var at = 0; at < pending.Count; at++)
            {
                var node = pending[at];
                if (node != fan.Node && node.Find("_PR0") != null && Named(node, "_PR0").Contains(resource) && !IsOff(node))
                    return true;
                for (var i = 0; i < node.ChildCount; i++)
                {
                    if (node.Child(i).AliasOf == null && node.Child(i).Object is AmlScopeObject)
                        pending.Add(node.Child(i));
                }
            }

            return false;
        }

        private bool IsOff(AmlNode node)
        {
            foreach (var fan in _fans)
            {
                if (fan.Node == node)
                    return fan.State == FanState.Off;
            }

            return false;
        }

        private Fan Get(AmlNode node)
        {
            foreach (var known in _fans)
            {
                if (known.Node == node)
                    return known;
            }

            var fan = new Fan(node);
            _fans.Add(fan);
            return fan;
        }

        // The nodes that a package of names gives, each once.
        private List<AmlNode> Named(AmlNode node, string name)
        {
            var found = new List<AmlNode>();
            if (!(_reader.Evaluate(node, name) is AmlPackage package))
                return found;
            for (var i = 0; i < package.Elements.Length && i < MostElements; i++)
            {
                var element = _interpreter.Element(package, i).Value;
                var named = element is AmlNodeReference reference ? reference.Node : element is AmlString text ? _interpreter.Find(text.ToString()) : null;
                if (named != null && !found.Contains(named))
                    found.Add(named);
            }

            return found;
        }

        // True when it has no such method: a fan has power resources, or methods of its own, or both.
        private bool Run(AmlNode node, string name)
        {
            var method = node.Find(name);
            if (method == null)
                return true;
            var result = _interpreter.Evaluate(method.AliasOf ?? method);
            if (result.Error == AmlError.None)
                return true;
            _log(node + "." + name + " failed: " + AmlErrors.Describe(result.Error));
            return false;
        }

        private readonly struct Wish
        {
            public Wish(AmlNode zone, byte level)
            {
                Zone = zone;
                Level = level;
            }

            public AmlNode Zone { get; }

            public byte Level { get; }
        }

        private enum FanState
        {
            Unknown,
            Off,
            On,
        }

        private sealed class Fan
        {
            public Fan(AmlNode node) => Node = node;

            public AmlNode Node { get; }

            public List<Wish> Wants { get; } = new List<Wish>();

            public FanState State { get; set; }
        }
    }
}
