using System;
using System.Threading;

namespace DotOS.User.Runtime.Gc
{
    /// <summary>
    /// The free blocks that one thread allocates from without the heap's lock (#230): a list for each small size class. Only the thread itself
    /// takes from them, and it can be stopped for a collection anywhere in <see cref="Take"/>; <see cref="_making"/> tells the collector so, which
    /// then leaves these blocks as they are. Lives in the thread's record. Pure: compiled into the user runtime and into tests/Host.
    /// </summary>
    internal unsafe struct ThreadBlocks
    {
        /// <summary>The size classes that have a list: blocks up to 1 KiB.</summary>
        public const int Classes = 20;

        // What a list is filled with at once: one portion at first, and twice as much each time after that, as filling is what threads wait for
        // each other at. Few sizes are used much, so all lists share the further portions: a thread never holds more than 60 KiB unused.
        private const ulong PortionBytes = 2048;
        private const int MostFurther = 7;
        private const int AllFurther = 10;

        private const ulong Nothing = 0;
        private const ulong Choosing = 1;

        // Nothing; Choosing, while it takes a block off its list; or the block that it is making an object of.
        private ulong _making;

        private fixed ulong _free[Classes];
        private fixed byte _further[Classes];
        private int _furtherGiven;

        /// <summary>With how many blocks to fill the empty list of a class now. Under the heap's lock.</summary>
        public int NextFill(int sizeClass)
        {
            int further = _further[sizeClass];
            var grown = Math.Min(Math.Min(2 * further + 1, MostFurther), further + AllFurther - _furtherGiven);
            _furtherGiven += grown - further;
            _further[sizeClass] = (byte)grown;
            return (int)((ulong)(1 + further) * PortionBytes / SizeClasses.BlockBytes(sizeClass));
        }

        /// <summary>
        /// Begins an object: a zeroed block of the class, or 0 when its list is empty. Until <see cref="Made"/>, which has to follow, the collector
        /// keeps the block, and takes it for no object yet.
        /// </summary>
        public ulong Take(int sizeClass)
        {
            // In this order, as the thread can be stopped between any two: nothing is ever off the list and not yet in _making.
            Volatile.Write(ref _making, Choosing);
            var block = Volatile.Read(ref _free[sizeClass]);
            if (block == 0)
                return 0;
            Volatile.Write(ref _making, block);
            Volatile.Write(ref _free[sizeClass], *(ulong*)block);
            GcHeap.Zero((byte*)block, SizeClasses.BlockBytes(sizeClass));
            return block;
        }

        /// <summary>The object of the last <see cref="Take"/> has its type, or there was none.</summary>
        public void Made() => Volatile.Write(ref _making, Nothing);

        /// <summary>Gives the thread a list for a class that it has none for. Under the heap's lock.</summary>
        public void Fill(int sizeClass, ulong blocks) => _free[sizeClass] = blocks;

        /// <summary>
        /// Before a sweep. With the thread stopped outside <see cref="Take"/>, or ended, its blocks go back: the sweep finds them free. In the middle of
        /// it, or when it may still run, they and the one it is making an object of are kept.
        /// </summary>
        public void Settle(GcHeap* heap, bool isStopped)
        {
            var making = Volatile.Read(ref _making);
            if (isStopped && making == Nothing)
            {
                for (var i = 0; i < Classes; i++)
                {
                    _free[i] = 0;
                    _further[i] = 0;
                }

                _furtherGiven = 0;
                return;
            }

            if (making > Choosing)
                heap->Keep(making);
            for (var i = 0; i < Classes; i++)
            {
                for (var block = _free[i]; block != 0; block = *(ulong*)block)
                    heap->Keep(block);
            }
        }

        /// <summary>Puts all blocks back into the heap, for a thread that ends. Under the heap's lock.</summary>
        public void GiveBack(GcHeap* heap)
        {
            for (var i = 0; i < Classes; i++)
            {
                var block = _free[i];
                _free[i] = 0;
                while (block != 0)
                {
                    var next = *(ulong*)block;
                    heap->Return(block);
                    block = next;
                }
            }
        }
    }
}
