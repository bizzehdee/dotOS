#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>The AML opcodes (ACPI 6.x, "AML Byte Stream Byte Values"); those after <see cref="Extended"/> are 0x100 and up here.</summary>
    internal static class AmlOp
    {
        public const byte NullName = 0x00;
        public const byte DualNamePrefix = 0x2E;
        public const byte MultiNamePrefix = 0x2F;

        public const int Zero = 0x00;
        public const int One = 0x01;
        public const int Alias = 0x06;
        public const int Name = 0x08;
        public const int Byte = 0x0A;
        public const int Word = 0x0B;
        public const int DWord = 0x0C;
        public const int String = 0x0D;
        public const int QWord = 0x0E;
        public const int Scope = 0x10;
        public const int Buffer = 0x11;
        public const int Package = 0x12;
        public const int VariablePackage = 0x13;
        public const int Method = 0x14;
        public const int External = 0x15;
        public const int Extended = 0x5B;
        public const int Local0 = 0x60;
        public const int Local7 = 0x67;
        public const int Arg0 = 0x68;
        public const int Arg6 = 0x6E;
        public const int Store = 0x70;
        public const int RefOf = 0x71;
        public const int Add = 0x72;
        public const int Concatenate = 0x73;
        public const int Subtract = 0x74;
        public const int Increment = 0x75;
        public const int Decrement = 0x76;
        public const int Multiply = 0x77;
        public const int Divide = 0x78;
        public const int ShiftLeft = 0x79;
        public const int ShiftRight = 0x7A;
        public const int And = 0x7B;
        public const int Nand = 0x7C;
        public const int Or = 0x7D;
        public const int Nor = 0x7E;
        public const int Xor = 0x7F;
        public const int Not = 0x80;
        public const int FindSetLeftBit = 0x81;
        public const int FindSetRightBit = 0x82;
        public const int DerefOf = 0x83;
        public const int ConcatenateTemplate = 0x84;
        public const int Mod = 0x85;
        public const int Notify = 0x86;
        public const int SizeOf = 0x87;
        public const int Index = 0x88;
        public const int Match = 0x89;
        public const int CreateDWordField = 0x8A;
        public const int CreateWordField = 0x8B;
        public const int CreateByteField = 0x8C;
        public const int CreateBitField = 0x8D;
        public const int ObjectType = 0x8E;
        public const int CreateQWordField = 0x8F;
        public const int LogicalAnd = 0x90;
        public const int LogicalOr = 0x91;
        public const int LogicalNot = 0x92;
        public const int LogicalEqual = 0x93;
        public const int LogicalGreater = 0x94;
        public const int LogicalLess = 0x95;
        public const int ToBuffer = 0x96;
        public const int ToDecimalString = 0x97;
        public const int ToHexString = 0x98;
        public const int ToInteger = 0x99;
        public const int ToStringOp = 0x9C;
        public const int CopyObject = 0x9D;
        public const int Mid = 0x9E;
        public const int Continue = 0x9F;
        public const int If = 0xA0;
        public const int Else = 0xA1;
        public const int While = 0xA2;
        public const int NoOperation = 0xA3;
        public const int Return = 0xA4;
        public const int Break = 0xA5;
        public const int BreakPoint = 0xCC;
        public const int Ones = 0xFF;

        public const int Mutex = 0x101;
        public const int Event = 0x102;
        public const int CondRefOf = 0x112;
        public const int CreateField = 0x113;
        public const int LoadTable = 0x11F;
        public const int Load = 0x120;
        public const int Stall = 0x121;
        public const int Sleep = 0x122;
        public const int Acquire = 0x123;
        public const int Signal = 0x124;
        public const int Wait = 0x125;
        public const int Reset = 0x126;
        public const int Release = 0x127;
        public const int FromBcd = 0x128;
        public const int ToBcd = 0x129;
        public const int Unload = 0x12A;
        public const int Revision = 0x130;
        public const int Debug = 0x131;
        public const int Fatal = 0x132;
        public const int Timer = 0x133;
        public const int OperationRegion = 0x180;
        public const int Field = 0x181;
        public const int Device = 0x182;
        public const int Processor = 0x183;
        public const int PowerResource = 0x184;
        public const int ThermalZone = 0x185;
        public const int IndexField = 0x186;
        public const int BankField = 0x187;
        public const int DataTableRegion = 0x188;

        // What follows an opcode without a package length, for moving past it: names, bytes, terms (a target is one), a name.
        // Match and String are not described here, nor the timeout Acquire ends with.

        public static int LeadingNames(int opcode) => opcode switch
        {
            Alias => 2,
            Name or External or Mutex or Event or OperationRegion or DataTableRegion => 1,
            _ => 0,
        };

        public static int LeadingBytes(int opcode) => opcode switch
        {
            Byte or Mutex or OperationRegion => 1,
            Word or External => 2,
            DWord => 4,
            Fatal => 5,
            QWord => 8,
            _ => 0,
        };

        /// <summary>-1 for an opcode that is not known.</summary>
        public static int Terms(int opcode)
        {
            if (opcode >= Local0 && opcode <= Arg6)
                return 0;
            switch (opcode)
            {
                case Zero or One or Ones or Byte or Word or DWord or QWord or Alias or External or Mutex or Event:
                case Revision or Debug or Timer or NoOperation or BreakPoint or Break or Continue:
                    return 0;
                case Name or RefOf or DerefOf or Increment or Decrement or SizeOf or ObjectType or LogicalNot or Return or Fatal:
                case Stall or Sleep or Signal or Reset or Release or Unload or Acquire:
                    return 1;
                case Store or CopyObject or Not or FindSetLeftBit or FindSetRightBit or FromBcd or ToBcd or CondRefOf or Load:
                case ToBuffer or ToDecimalString or ToHexString or ToInteger or LogicalAnd or LogicalOr or LogicalEqual:
                case LogicalGreater or LogicalLess or Notify or Wait or OperationRegion:
                case CreateBitField or CreateByteField or CreateWordField or CreateDWordField or CreateQWordField:
                    return 2;
                case Add or Subtract or Multiply or ShiftLeft or ShiftRight or And or Nand or Or or Nor or Xor or Mod:
                case Concatenate or ConcatenateTemplate or Index or ToStringOp or DataTableRegion or CreateField:
                    return 3;
                case Divide or Mid:
                    return 4;
                case LoadTable:
                    return 6;
                default:
                    return -1;
            }
        }

        /// <summary>Whether term <paramref name="index"/> of the opcode is a SuperName or a target rather than a value.</summary>
        public static bool IsSuperName(int opcode, int index) => opcode switch
        {
            RefOf or CondRefOf or Increment or Decrement or SizeOf or ObjectType or Signal or Reset or Release or Acquire or Load or Unload => true,
            Notify or Wait => index == 0,
            Store or CopyObject or Not or FindSetLeftBit or FindSetRightBit or FromBcd or ToBcd => index == 1,
            ToBuffer or ToDecimalString or ToHexString or ToInteger => index == 1,
            Add or Subtract or Multiply or ShiftLeft or ShiftRight or And or Nand or Or or Nor or Xor or Mod => index == 2,
            Concatenate or ConcatenateTemplate or Index or ToStringOp => index == 2,
            Divide => index >= 2,
            Mid => index == 3,
            _ => false,
        };

        public static bool EndsWithName(int opcode) => opcode switch
        {
            CreateBitField or CreateByteField or CreateWordField or CreateDWordField or CreateQWordField or CreateField => true,
            _ => false,
        };

        /// <summary>Whether a package length follows the opcode, so that what it holds can be skipped.</summary>
        public static bool HasLength(int opcode) => opcode switch
        {
            Scope or Buffer or Package or VariablePackage or Method or If or Else or While => true,
            Field or Device or Processor or PowerResource or ThermalZone or IndexField or BankField => true,
            _ => false,
        };
    }
}
