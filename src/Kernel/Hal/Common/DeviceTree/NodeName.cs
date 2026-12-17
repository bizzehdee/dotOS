namespace DotKernel.Hal.DeviceTree
{
    /// <summary>A node's name as it is in the tree, for matching prefixes such as <c>core</c> or <c>cpu@</c>.</summary>
    internal readonly unsafe struct NodeName
    {
        private readonly byte* _bytes;
        private readonly uint _length;

        public NodeName(byte* bytes, uint length)
        {
            _bytes = bytes;
            _length = length;
        }

        /// <summary>Whether the name is <paramref name="prefix"/> followed by decimal digits only; their value.</summary>
        public bool IsNumbered(string prefix, out int number)
        {
            number = -1;
            if (_length <= (uint)prefix.Length)
                return false;
            for (var i = 0; i < prefix.Length; i++)
            {
                if (_bytes[i] != (byte)prefix[i])
                    return false;
            }

            var value = 0;
            for (var i = (uint)prefix.Length; i < _length; i++)
            {
                var digit = _bytes[i] - (byte)'0';
                if (digit < 0 || digit > 9 || value > 100_000)
                    return false;
                value = value * 10 + digit;
            }

            number = value;
            return true;
        }

        /// <summary>Whether the name is <c>cpu</c> or <c>cpu@…</c>.</summary>
        public bool IsCpu => _length >= 3 && _bytes[0] == (byte)'c' && _bytes[1] == (byte)'p' && _bytes[2] == (byte)'u'
            && (_length == 3 || _bytes[3] == (byte)'@');
    }
}
