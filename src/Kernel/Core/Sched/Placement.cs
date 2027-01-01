#nullable disable

using System;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Sched
{
    /// <summary>
    /// Where a starting or waking thread runs, and where an idle CPU steals from (plan §2, "Topology-aware",
    /// #26). Only CPUs that are online and in the thread's affinity count, or all that are online when none of its own is (#101). A thread goes back to its last CPU
    /// if that is idle (its cache is warm); otherwise to an idle CPU, preferring on hybrid machines the class
    /// that suits it (performance for real-time and fair, efficiency for idle class), then a core whose SMT
    /// siblings are all idle, then the last CPU's last-level cache, then its node; with no idle CPU, to the
    /// least loaded in the same order. On a machine with several NUMA nodes a thread's group has a home (#103), where its memory is:
    /// a CPU there is nearer than any other, and an idle one there is taken before an idle last CPU elsewhere.
    /// </summary>
    internal static class Placement
    {
        private const long FarGapShare = 4;
        private const long TurnNanoseconds = 100_000_000;

        public static int Choose(SchedEntity entity, int lastCpu, ReadOnlySpan<CpuView> cpus)
        {
            var affinity = Usable(entity.Affinity, cpus);
            var home = Home(entity);
            if (lastCpu >= 0 && lastCpu < cpus.Length && Allowed(affinity, lastCpu, cpus) && cpus[lastCpu].Idle
                && (home < 0 || cpus[lastCpu].Node == home || !AnyIdleOn(home, affinity, cpus)))
                return lastCpu;

            var hybrid = IsHybrid(cpus);
            var wanted = entity.Class == SchedClass.Idle ? CoreClass.Efficiency : CoreClass.Performance;
            var best = -1;
            long bestScore = 0;
            for (var pass = 0; pass < 2 && best < 0; pass++)
            {
                var idleOnly = pass == 0;
                for (var i = 0; i < cpus.Length; i++)
                {
                    if (!Allowed(affinity, i, cpus) || (idleOnly && !cpus[i].Idle))
                        continue;
                    long score = 0;
                    if (hybrid && cpus[i].Class != wanted)
                        score += 1L << 60;
                    if (idleOnly && !CoreIdle(i, cpus))
                        score += 1L << 58;
                    score += (long)Distance(home, lastCpu, i, cpus) << 56;
                    if (!idleOnly)
                        score += cpus[i].Load >> 8;
                    if (best < 0 || score < bestScore)
                    {
                        best = i;
                        bestScore = score;
                    }
                }
            }

            return best >= 0 ? best : lastCpu >= 0 ? lastCpu : 0;
        }

        /// <summary>
        /// The CPU an idle <paramref name="self"/> should steal from: one with something queued besides what it
        /// runs, nearest first (same last-level cache, then node), the most loaded at the same distance; -1 if none.
        /// </summary>
        public static int FindBusiest(int self, ReadOnlySpan<CpuView> cpus)
        {
            var best = -1;
            var bestDistance = 0;
            for (var i = 0; i < cpus.Length; i++)
            {
                if (i == self || !cpus[i].Online || cpus[i].Count < 2)
                    continue;
                var distance = Distance(self, i, cpus);
                if (best < 0 || distance < bestDistance || (distance == bestDistance && cpus[i].Load > cpus[best].Load))
                {
                    best = i;
                    bestDistance = distance;
                }
            }

            return best;
        }

        /// <summary>
        /// Periodic balancing (#26): the CPU whose load is furthest from <paramref name="self"/>'s, above or
        /// below, among those a thread could move between (the heavier one has a thread to spare); -1 if none.
        /// Equal loads are what make groups fair: a group's share of the machine is its weight over the load
        /// each CPU carries, so every CPU must carry about the same. A CPU of another NUMA node counts only if the difference is
        /// more than a quarter of the heavier load (#103): what moves there is far from its memory.
        /// </summary>
        public static int FindImbalance(int self, ReadOnlySpan<CpuView> cpus)
        {
            var best = -1;
            long bestGap = 0;
            for (var i = 0; i < cpus.Length; i++)
            {
                if (i == self || !cpus[i].Online)
                    continue;
                var gap = cpus[i].Load - cpus[self].Load;
                var heavierHasSpare = gap > 0 ? cpus[i].Count >= 2 : cpus[self].Count >= 2;
                var magnitude = gap < 0 ? -gap : gap;
                var heavier = gap > 0 ? cpus[i].Load : cpus[self].Load;
                if (cpus[i].Node != cpus[self].Node && magnitude <= heavier / FarGapShare)
                    continue;
                if (heavierHasSpare && magnitude > bestGap)
                {
                    best = i;
                    bestGap = magnitude;
                }
            }

            return best;
        }

        /// <summary>
        /// When no move brings the loads closer together (<see cref="FindImbalance"/>), threads take turns at sharing a CPU (#232), or three
        /// programs on two CPUs would keep a half, a half and a whole one for ever. The CPU that <paramref name="self"/>, the heavier one, gives a thread to: the lightest one
        /// of its node, and of several the one whose last turn is the longest ago; -1 for none now. Each CPU has a turn at most once in
        /// <see cref="TurnNanoseconds"/>, and waits twice as long while another as heavy as it has not had one since.
        /// </summary>
        public static int FindTurn(int self, long now, ReadOnlySpan<CpuView> cpus)
        {
            var since = now - cpus[self].TurnAt;
            if (since < TurnNanoseconds)
                return -1;
            var best = -1;
            for (var i = 0; i < cpus.Length; i++)
            {
                if (!cpus[i].Online || cpus[i].Node != cpus[self].Node || i == self)
                    continue;
                if (cpus[i].Load >= cpus[self].Load)
                {
                    if (cpus[i].Count > 1 && cpus[i].TurnAt < cpus[self].TurnAt && since < 2 * TurnNanoseconds)
                        return -1;
                    continue;
                }

                if (now - cpus[i].TurnAt >= TurnNanoseconds
                    && (best < 0 || cpus[i].Load < cpus[best].Load || (cpus[i].Load == cpus[best].Load && cpus[i].TurnAt < cpus[best].TurnAt)))
                    best = i;
            }

            return best;
        }

        // -1 for none: a machine with one node, or a kernel thread.
        private static int Home(SchedEntity entity) => entity.Group == null ? -1 : entity.Group.HomeNode;

        private static bool AnyIdleOn(int node, ulong affinity, ReadOnlySpan<CpuView> cpus)
        {
            for (var i = 0; i < cpus.Length; i++)
            {
                if (cpus[i].Node == node && cpus[i].Idle && Allowed(affinity, i, cpus))
                    return true;
            }

            return false;
        }

        // With a home: 0 there and by the last CPU's cache, 1 there, 2 elsewhere by that cache, 3 elsewhere.
        private static int Distance(int home, int last, int to, ReadOnlySpan<CpuView> cpus)
        {
            if (home < 0)
                return Distance(last, to, cpus);
            var isWarm = last >= 0 && last < cpus.Length && cpus[last].LastLevelCache == cpus[to].LastLevelCache;
            return (cpus[to].Node == home ? 0 : 2) + (isWarm ? 0 : 1);
        }

        private static bool Allowed(ulong affinity, int cpu, ReadOnlySpan<CpuView> cpus) =>
            cpus[cpu].Online && cpu < 64 && (affinity & (1UL << cpu)) != 0;

        private static ulong Usable(ulong affinity, ReadOnlySpan<CpuView> cpus)
        {
            for (var i = 0; i < cpus.Length; i++)
            {
                if (Allowed(affinity, i, cpus))
                    return affinity;
            }

            return SchedEntity.AllCpus;
        }

        // Every SMT sibling of `cpu` idle: a whole core to itself.
        private static bool CoreIdle(int cpu, ReadOnlySpan<CpuView> cpus)
        {
            for (var i = 0; i < cpus.Length; i++)
            {
                if (i != cpu && cpus[i].Online && cpus[i].Core == cpus[cpu].Core && !cpus[i].Idle)
                    return false;
            }

            return true;
        }

        // 0 the same CPU or last-level cache, 1 the same node, 2 further; 0 with no previous CPU.
        private static int Distance(int from, int to, ReadOnlySpan<CpuView> cpus)
        {
            if (from < 0 || from >= cpus.Length)
                return 0;
            if (cpus[from].LastLevelCache == cpus[to].LastLevelCache)
                return 0;
            return cpus[from].Node == cpus[to].Node ? 1 : 2;
        }

        private static bool IsHybrid(ReadOnlySpan<CpuView> cpus)
        {
            for (var i = 0; i < cpus.Length; i++)
            {
                if (cpus[i].Class != CoreClass.Unknown)
                    return true;
            }

            return false;
        }
    }
}
