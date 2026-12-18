using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKernel.Tests.Integration.Infrastructure;
using DotKernel.Tools.Sign;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// Memory-safety tooling (#45, plan P2) as the build leaves it: the safe corlib surface hands out no unchecked memory, the
/// safe programs are signed with the build key and verify, and test programs are not signed.
/// </summary>
public sealed class SafetyTests
{
    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Fact]
    public void TheSafeCorlibSurfaceHasNoPointersAndNoUnsafe()
    {
        var path = Path.Combine(RepositoryLayout.RepositoryRoot, "src", "Corlib.Safe", "bin", "Release", "net11.0", "DotKernel.Corlib.dll");
        Assert.True(File.Exists(path), $"{path} is missing: run build/build.sh first.");
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var offenders = new List<string>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(typeHandle);
            if (!IsVisible(metadata, type))
                continue;
            var typeName = metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
            if (typeName is "System.Runtime.CompilerServices.Unsafe" || typeName.StartsWith("Internal.", StringComparison.Ordinal))
                offenders.Add(typeName);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                var access = method.Attributes & MethodAttributes.MemberAccessMask;
                if (access is not (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem))
                    continue;
                var signature = method.DecodeSignature(new PointerFinder(), null);
                if (signature.ReturnType || signature.ParameterTypes.Any(p => p))
                    offenders.Add(typeName + "." + metadata.GetString(method.Name));
            }

            foreach (var fieldHandle in type.GetFields())
            {
                var field = metadata.GetFieldDefinition(fieldHandle);
                var access = field.Attributes & FieldAttributes.FieldAccessMask;
                if (access is (FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem) && field.DecodeSignature(new PointerFinder(), null))
                    offenders.Add(typeName + "." + metadata.GetString(field.Name));
            }
        }

        Assert.True(offenders.Count == 0, "the safe surface exposes unchecked memory: " + string.Join(", ", offenders));
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public void SafeProgramsAreSignedAndTestProgramsAreNot(string arch)
    {
        var user = Path.GetDirectoryName(RepositoryLayout.InitImage(arch))!;
        var publicKey = File.ReadAllText(Path.Combine(user, "dotkernel-build.pub"));
        var init = Path.Combine(user, "init");
        Assert.Null(Signer.VerificationFailure(init, File.ReadAllText(init + ".sig"), publicKey));
        Assert.Contains("kind Subsystem", File.ReadAllText(init + ".sig"), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(user, "kernel-tests.sig")), "a test program was signed");
        Assert.False(File.Exists(Path.Combine(user, "syscall-fuzzer.sig")), "a test program was signed");
    }

    private static bool IsVisible(MetadataReader metadata, TypeDefinition type)
    {
        var visibility = type.Attributes & TypeAttributes.VisibilityMask;
        if (visibility == TypeAttributes.Public)
            return true;
        if (visibility is not (TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem))
            return false;
        return IsVisible(metadata, metadata.GetTypeDefinition(type.GetDeclaringType()));
    }

    // True for any type that is or contains a pointer or function pointer.
    private sealed class PointerFinder : ISignatureTypeProvider<bool, object?>
    {
        public bool GetPointerType(bool elementType) => true;

        public bool GetFunctionPointerType(MethodSignature<bool> signature) => true;

        public bool GetArrayType(bool elementType, ArrayShape shape) => elementType;

        public bool GetByReferenceType(bool elementType) => elementType;

        public bool GetGenericInstantiation(bool genericType, ImmutableArray<bool> typeArguments) => genericType || typeArguments.Any(t => t);

        public bool GetGenericMethodParameter(object? genericContext, int index) => false;

        public bool GetGenericTypeParameter(object? genericContext, int index) => false;

        public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => unmodifiedType;

        public bool GetPinnedType(bool elementType) => elementType;

        public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => false;

        public bool GetSZArrayType(bool elementType) => elementType;

        public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => false;
    }
}
