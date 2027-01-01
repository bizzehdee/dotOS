#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Fs.Fat32
{
    // What directories say (#76).
    internal sealed partial class FatVolume
    {
        private const int MostParents = 4096;
        private const uint MostNumber = 999_999;
        private const uint NoEnd = uint.MaxValue;

        public Status Create(ulong directory, string name, bool isDirectory, ulong time, out ulong node)
        {
            node = 0;
            var status = ForChange(directory, name, out var into);
            if (status != Status.Ok)
                return status;
            if (!FatName.IsAllowed(name))
                return Status.InvalidArgument;
            status = PlanEntry(into!, name, null, out var plan);
            if (status != Status.Ok)
                return status;

            uint first = 0;
            if (isDirectory)
            {
                status = MakeDirectoryCluster(into!, time, out first);
                if (status != Status.Ok)
                    return status;
            }

            var raw = new byte[FatEntry.Bytes];
            raw[11] = isDirectory ? FatEntry.Directory : FatEntry.Archive;
            FatEntry.SetCluster(raw, first);
            FatEntry.SetCreated(raw, time);
            FatEntry.SetModified(raw, time);
            var entry = new FatEntry();
            raw.AsSpan().CopyTo(entry.Raw);
            status = AddEntry(into!, name, plan!, entry);
            FatNode? made = null;
            if (status == Status.Ok)
                status = Take(entry, out made);
            if (status != Status.Ok)
            {
                if (first != 0)
                    FreeFrom(first);
                return status;
            }

            made!.Holds++;
            node = made.Id;
            return Status.Ok;
        }

        public Status Remove(ulong directory, string name)
        {
            FatEntry? found = null;
            var status = ForChange(directory, name, out var from);
            if (status == Status.Ok)
                status = Find(from!, name, out found);
            if (status != Status.Ok)
                return status;
            status = Take(found!, out var node);
            if (status != Status.Ok)
                return status;
            if (node!.IsProtected)
                status = Status.MissingRights;
            else if (node.IsDirectory)
                status = IsEmpty(node);
            if (status == Status.Ok)
                status = ClearEntry(from!, found!);
            if (status != Status.Ok)
            {
                Forget(node);
                return status;
            }

            _byEntry.Remove(node.EntryAt);
            node.EntryAt = 0;
            node.IsRemoved = true;
            if (node.Holds != 0)
            {
                _removed++;
                return Status.Ok;
            }

            _nodes.Remove(node.Id);
            return FreeFrom(node.FirstCluster);
        }

        public Status Rename(ulong directory, string name, ulong newDirectory, string newName)
        {
            var status = ForChange(directory, name, out var from);
            FatNode? into = null;
            FatEntry? found = null, other = null;
            if (status == Status.Ok)
                status = ForChange(newDirectory, newName, out into);
            if (status == Status.Ok)
                status = Find(from!, name, out found);
            if (status != Status.Ok)
                return status;
            if (!FatName.IsAllowed(newName))
                return Status.InvalidArgument;
            status = Find(into!, newName, out other);
            if (status == Status.Ok && other!.At != found!.At)
                return Status.AlreadyExists;
            if (status is not (Status.Ok or Status.NotFound))
                return status;
            if (found!.IsDirectory && from != into)
            {
                status = CheckNotWithin(into!, found.FirstCluster);
                if (status != Status.Ok)
                    return status;
            }

            status = PlanEntry(into!, newName, found, out var plan);
            var entry = new FatEntry();
            found.Raw.AsSpan().CopyTo(entry.Raw);
            entry.Raw[FatEntry.SmallLettersAt] = 0;                              // NT's bits were the old name's
            if (status == Status.Ok)
                status = AddEntry(into!, newName, plan!, entry);
            if (status != Status.Ok)
                return status;

            // The volume must never be without either, so unless one write does both, the new one goes there first.
            if (!AreTogether(from!, found, into!, entry))
                status = WriteBack();
            if (status == Status.Ok)
                status = ClearEntry(from!, found);
            if (status != Status.Ok)
            {
                ClearEntry(into!, entry);
                return status;
            }

            if (_byEntry.Remove(found.At, out var node))
            {
                node.EntryAt = entry.At;
                _byEntry.Add(entry.At, node);
            }

            if (!found.IsDirectory || from == into)
                return Status.Ok;
            var parent = new byte[FatEntry.Bytes];
            var place = _geometry.PlaceOf(found.FirstCluster) + FatEntry.Bytes;
            status = Directories.Read(place, parent);
            if (status != Status.Ok)
                return status;
            FatEntry.SetCluster(parent, into == _root ? 0 : into!.FirstCluster);
            return Directories.Change(place, parent);
        }

        public Status Exchange(ulong directory, string name, string otherName)
        {
            FatEntry? one = null, other = null;
            var status = ForChange(directory, name, out var within);
            if (status == Status.Ok)
                status = Find(within!, name, out one);
            if (status == Status.Ok)
                status = Find(within!, otherName, out other);
            if (status != Status.Ok)
                return status;
            if (!one!.IsDirectory || !other!.IsDirectory)
                return Status.WrongType;
            if (one.At == other.At)
                return Status.Ok;
            // Only what one write does is done as a whole when the power goes.
            const uint together = DirectoryWalk.SlotsTogether * FatEntry.Bytes;
            if (one.At / together != other.At / together)
                return Status.NotImplemented;

            var start = one.At < other.At ? one.At : other.At;
            var both = new byte[(one.At < other.At ? other.At : one.At) - start + FatEntry.Bytes];
            status = Directories.Read(start, both);
            if (status != Status.Ok)
                return status;
            // All but the short name, and whether that is shown in small letters. The long names stay, too: they go with the short ones.
            var (a, b) = ((int)(one.At - start), (int)(other.At - start));
            for (var i = FatName.ShortBytes; i < FatEntry.Bytes; i++)
            {
                if (i != FatEntry.SmallLettersAt)
                    (both[a + i], both[b + i]) = (both[b + i], both[a + i]);
            }

            status = Directories.Change(start, both);
            if (status != Status.Ok)
                return status;
            _byEntry.Remove(one.At, out var first);
            _byEntry.Remove(other.At, out var second);
            Move(first, other.At);
            Move(second, one.At);
            return Status.Ok;
        }

        private void Move(FatNode? node, ulong entryAt)
        {
            if (node == null)
                return;
            node.EntryAt = entryAt;
            _byEntry.Add(entryAt, node);
        }

        private Status ForChange(ulong directory, string name, out FatNode? node)
        {
            if (!_nodes.TryGetValue(directory, out node))
                return Status.InvalidArgument;
            if (!node.IsDirectory)
                return Status.WrongType;
            var status = CanChange();
            // A removed directory takes nothing in.
            return status != Status.Ok ? status : node.IsRemoved ? Status.NotFound : name.Length == 0 ? Status.InvalidArgument : Status.Ok;
        }

        // Its first cluster, with itself and its parent in it.
        private Status MakeDirectoryCluster(FatNode parent, ulong time, out uint cluster)
        {
            var made = new FatNode(0, isDirectory: true, 0, 0);
            var status = GrowDirectory(made, 1);
            cluster = made.FirstCluster;
            if (status != Status.Ok)
                return status;
            var both = new byte[2 * FatEntry.Bytes];
            for (var i = 0; i < 2; i++)
            {
                var raw = both.AsSpan(i * FatEntry.Bytes, FatEntry.Bytes);
                raw.Slice(0, FatName.ShortBytes).Fill((byte)' ');
                raw.Slice(0, i + 1).Fill((byte)'.');
                raw[11] = FatEntry.Directory;
                FatEntry.SetCluster(raw, i == 0 ? cluster : parent == _root ? 0 : parent.FirstCluster);
                FatEntry.SetCreated(raw, time);
                FatEntry.SetModified(raw, time);
            }

            status = Directories.Change(_geometry.PlaceOf(cluster), both);
            if (status != Status.Ok)
            {
                FreeFrom(cluster);
                cluster = 0;
            }

            return status;
        }

        // New clusters of a directory are empty before anything names them.
        private Status GrowDirectory(FatNode directory, uint clusters)
        {
            var had = 0u;
            var status = Follow(directory, clusters - 1, out var last, out var reached);
            if (status != Status.NotFound)
                return status;
            if (last != 0)
                had = reached + 1;
            status = GiveClusters(directory, clusters);
            for (var index = had; status == Status.Ok && index < clusters; index++)
            {
                status = Follow(directory, index, out var cluster, out _);
                if (status != Status.Ok)
                    break;
                status = Directories.Clear(_geometry.PlaceOf(cluster), _geometry.ClusterBytes);
            }

            if (status != Status.Ok)
                Trim(directory, had);
            return status;
        }

        private Status IsEmpty(FatNode directory)
        {
            var status = new DirectoryWalk(this, directory).Next(out _);
            return status == Status.Ok ? Status.NotEmpty : status == Status.NotFound ? Status.Ok : status;
        }

        // Whether `directory` is, or is in, the one that begins at `cluster`.
        private Status CheckNotWithin(FatNode directory, uint cluster)
        {
            var at = directory == _root ? 0 : directory.FirstCluster;
            var raw = new byte[FatEntry.Bytes];
            for (var i = 0; i < MostParents; i++)
            {
                if (at == 0 || at == _geometry.RootCluster)
                    return Status.Ok;
                if (at == cluster)
                    return Status.InvalidArgument;
                if (!_geometry.IsCluster(at))
                    break;
                var status = Directories.Read(_geometry.PlaceOf(at) + FatEntry.Bytes, raw);
                if (status != Status.Ok)
                    return status;
                if (raw[0] != '.' || raw[1] != '.' || (raw[11] & FatEntry.Directory) == 0)
                    break;
                at = FatEntry.ClusterOf(raw);
            }

            return Damage("a directory that is in no other");
        }

        // Where a new entry goes, and its short name, which no other there has. `moved` is about to go from the same directory, or null.
        private Status PlanEntry(FatNode directory, string name, FatEntry? moved, out EntryPlan? plan)
        {
            plan = null;
            var shortName = new byte[FatName.ShortBytes];
            var isWhole = FatName.ToShort(name, shortName, out var isExact);
            var slots = isWhole ? 1u : (uint)FatEntry.Parts(name) + 1;
            var walk = new DirectoryWalk(this, directory) { Wanted = slots };
            var taken = new HashSet<string>();
            Status status;
            while ((status = walk.Next(out var entry)) == Status.Ok)
            {
                if (moved != null && entry!.At == moved.At)
                    continue;
                if (entry!.IsCalled(name))
                    return Status.AlreadyExists;
                // Only these can be in the way.
                if (entry.Raw[0] == shortName[0])
                    taken.Add(Key(entry.Raw));
            }

            if (status != Status.NotFound)
                return status;
            if (!walk.HasRoom && walk.Room + slots > DirectoryWalk.MostSlots)
                return Status.NoSpace;
            if ((!isExact || taken.Contains(Key(shortName))) && !MakeUnique(shortName, name, taken))
                return Status.NoSpace;
            plan = new EntryPlan(shortName, walk.Room, isWhole ? 0 : FatEntry.Parts(name), walk.HasRoom ? NoEnd : walk.Slot);
            return Status.Ok;
        }

        private static bool MakeUnique(byte[] shortName, string name, HashSet<string> taken)
        {
            var candidate = new byte[FatName.ShortBytes];
            var start = new byte[FatName.ShortBytes];
            shortName.AsSpan().CopyTo(start);
            for (uint number = 1; number <= MostNumber; number++)
            {
                if (number == 5)
                    FatName.Scatter(start, name);           // more than a few begin alike
                start.AsSpan().CopyTo(candidate);
                FatName.Number(candidate, number < 5 ? number : number - 4);
                if (taken.Contains(Key(candidate)))
                    continue;
                candidate.AsSpan().CopyTo(shortName);
                return true;
            }

            return false;
        }

        private static string Key(byte[] shortName)
        {
            var characters = new char[FatName.ShortBytes];
            for (var i = 0; i < characters.Length; i++)
                characters[i] = (char)shortName[i];
            return new string(characters);
        }

        // Writes the entry whose attributes, cluster, size and times `entry` has, and says there where it is.
        private Status AddEntry(FatNode directory, string name, EntryPlan plan, FatEntry entry)
        {
            var last = plan.Slot + (uint)plan.Parts;
            var perCluster = _geometry.ClusterBytes / FatEntry.Bytes;
            var status = GrowDirectory(directory, last / perCluster + 1);
            if (status != Status.Ok)
                return status;
            if (plan.End != NoEnd && last + 1 < DirectoryWalk.MostSlots)
            {
                // It covers the mark that nothing follows. What does then may be anything.
                status = FindSlot(directory, last + 1, out var after, out _);
                if (status == Status.Ok)
                    status = Directories.Change(after, new byte[FatEntry.Bytes]);
                if (status is not (Status.Ok or Status.NotFound))
                    return status;
                // Nor may the mark be in front of it.
                for (var slot = plan.End; slot < plan.Slot; slot++)
                {
                    status = FindSlot(directory, slot, out var between, out _);
                    if (status == Status.Ok)
                        status = Directories.Change(between, new[] { FatName.Free });
                    if (status != Status.Ok)
                        return status;
                }
            }

            plan.ShortName.AsSpan().CopyTo(entry.Raw);
            entry.FirstSlot = plan.Slot;
            entry.Slot = last;
            var checksum = FatName.Checksum(plan.ShortName);
            var raw = new byte[FatEntry.Bytes];
            for (var slot = plan.Slot; slot <= last; slot++)
            {
                status = FindSlot(directory, slot, out var at, out _);
                if (status == Status.Ok)
                {
                    var part = (int)(last - slot);
                    if (part != 0)
                        FatEntry.WritePart(raw, name, part, checksum);
                    status = Directories.Change(at, part == 0 ? entry.Raw : raw);
                    entry.At = at;
                }

                if (status != Status.Ok)
                {
                    entry.Slot = slot;
                    ClearEntry(directory, entry);
                    return status;
                }
            }

            return Status.Ok;
        }

        private Status ClearEntry(FatNode directory, FatEntry entry)
        {
            var mark = new[] { FatName.Free };
            // The short one first: without it the others are nothing.
            for (var slot = entry.Slot + 1; slot-- > entry.FirstSlot;)
            {
                var status = FindSlot(directory, slot, out var at, out _);
                if (status == Status.Ok)
                    status = Directories.Change(at, mark);
                if (status != Status.Ok)
                    return slot == entry.Slot ? status : Status.Ok;
            }

            return Status.Ok;
        }

        // Whether both entries are in one sector.
        private bool AreTogether(FatNode from, FatEntry a, FatNode into, FatEntry b)
        {
            if (from != into || FindSlot(from, a.FirstSlot, out var first, out _) != Status.Ok || FindSlot(into, b.FirstSlot, out var second, out _) != Status.Ok)
                return false;
            const uint together = DirectoryWalk.SlotsTogether * FatEntry.Bytes;
            var sector = a.At / together;
            return b.At / together == sector && first / together == sector && second / together == sector;
        }

        // Its size, its first cluster, and that it was changed.
        private Status WriteEntry(FatNode node, ulong time)
        {
            node.Modified = time;
            if (node.IsRemoved)
                return Status.Ok;
            var raw = new byte[FatEntry.Bytes];
            var status = Directories.Read(node.EntryAt, raw);
            if (status != Status.Ok)
                return status;
            raw[11] |= FatEntry.Archive;
            FatEntry.SetCluster(raw, node.FirstCluster);
            FatEntry.SetModified(raw, time);
            Le.Write32(raw, 28, node.Length);
            return Directories.Change(node.EntryAt, raw);
        }

        private sealed class EntryPlan
        {
            public EntryPlan(byte[] shortName, uint slot, int parts, uint end)
            {
                ShortName = shortName;
                Slot = slot;
                Parts = parts;
                End = end;
            }

            public byte[] ShortName { get; }

            public uint Slot { get; }

            /// <summary>Of the long name, 0 without one.</summary>
            public int Parts { get; }

            /// <summary>The place where the directory's entries ended, which the new one covers or leaves behind; <see cref="NoEnd"/> when it does not.</summary>
            public uint End { get; }
        }
    }
}
