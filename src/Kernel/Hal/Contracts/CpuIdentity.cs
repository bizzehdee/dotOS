namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// Which CPU this is: the vendor's name, and an architecture-defined identification value
    /// (<see cref="Code"/>) under the name the architecture gives it (<see cref="CodeName"/>).
    /// </summary>
    internal readonly struct CpuIdentity
    {
        public CpuIdentity(string vendor, string codeName, ulong code)
        {
            Vendor = vendor;
            CodeName = codeName;
            Code = code;
        }

        public string Vendor { get; }

        public string CodeName { get; }

        public ulong Code { get; }
    }
}
