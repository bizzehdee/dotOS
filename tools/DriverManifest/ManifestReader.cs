using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKernel.Drivers;

namespace DotKernel.Tools.DriverManifest;

/// <summary>
/// Builds a driver's <see cref="Drivers.DriverManifest"/> from the attributes in its compiled IL (#50): the one class marked
/// [Driver], its [Provides], match, [BootStart] and [Requires] attributes, the architectures being built and the current
/// driver ABI. Read with System.Reflection.Metadata, so no code of the driver runs. The result must also pass
/// <see cref="Drivers.DriverManifest.TryParse"/>, so the build writes nothing the Device subsystem would refuse.
/// </summary>
public static class ManifestReader
{
    private const string Namespace = "DotKernel.Drivers.";

    public static bool TryRead(string assembly, IReadOnlyList<string> architectures, out Drivers.DriverManifest manifest, out string error)
    {
        manifest = new Drivers.DriverManifest();
        using var stream = File.OpenRead(assembly);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
        {
            error = "not a .NET assembly";
            return false;
        }

        var metadata = pe.GetMetadataReader();
        var provider = new TypeNames();
        TypeDefinition? driver = null;
        string driverName = string.Empty;
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            var marked = false;
            var other = false;
            foreach (var attributeHandle in type.GetCustomAttributes())
            {
                var name = AttributeTypeName(metadata, metadata.GetCustomAttribute(attributeHandle));
                if (name == Namespace + "DriverAttribute")
                    marked = true;
                else if (name.StartsWith(Namespace, StringComparison.Ordinal) && name.EndsWith("Attribute", StringComparison.Ordinal))
                    other = true;
            }

            var typeName = metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
            if (other && !marked)
            {
                error = $"{typeName} has driver attributes but no [Driver]";
                return false;
            }

            if (!marked)
                continue;
            if (driver != null)
            {
                error = $"two classes are marked [Driver]: {driverName} and {typeName}";
                return false;
            }

            driver = type;
            driverName = typeName;
        }

        if (driver == null)
        {
            error = "no class is marked [Driver]";
            return false;
        }

        manifest.Abi = DriverAbi.Current;
        foreach (var architecture in architectures)
            manifest.Architectures.Add(architecture);
        foreach (var attributeHandle in driver.Value.GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(attributeHandle);
            var name = AttributeTypeName(metadata, attribute);
            if (!name.StartsWith(Namespace, StringComparison.Ordinal))
                continue;
            var value = attribute.DecodeValue(provider);
            Apply(manifest, name.Substring(Namespace.Length), value);
        }

        // An unknown [Feeds] bit would be dropped from the text, so it fails here instead (#55).
        if ((manifest.Feeds & ~(DriverFeeds.Input | DriverFeeds.Time | DriverFeeds.Console)) != 0)
        {
            error = $"{driverName}: [Feeds] names a subsystem that does not exist";
            return false;
        }

        // The written text must read back as it was meant: the Device subsystem parses it with the same rules.
        if (!Drivers.DriverManifest.TryParse(manifest.Write(), out var checkedManifest, out error))
        {
            error = $"{driverName}: {error}";
            return false;
        }

        manifest = checkedManifest;
        error = string.Empty;
        return true;
    }

    private static void Apply(Drivers.DriverManifest manifest, string attribute, CustomAttributeValue<string> value)
    {
        var fixedArguments = value.FixedArguments;
        switch (attribute)
        {
            case "DriverAttribute":
                manifest.Name = (string?)fixedArguments[0].Value ?? string.Empty;
                manifest.Version = "1.0.0";
                foreach (var named in value.NamedArguments)
                {
                    if (named.Name == "Version")
                        manifest.Version = (string?)named.Value ?? string.Empty;
                    else if (named.Name == "Kind")
                        manifest.Kind = (DriverKind)(int)named.Value!;
                    else if (named.Name == "Instances")
                        manifest.Instances = (DriverInstances)(int)named.Value!;
                }

                break;
            case "ProvidesAttribute":
                manifest.Interfaces.Add(SimpleName((string?)fixedArguments[0].Value ?? string.Empty));
                break;
            case "BootStartAttribute":
                manifest.BootStart = true;
                break;
            case "RequiresAttribute":
                manifest.Capabilities = (DriverResources)(int)fixedArguments[0].Value!;
                break;
            case "FeedsAttribute":
                manifest.Feeds = (DriverFeeds)(int)fixedArguments[0].Value!;
                break;
            case "SettingAttribute":
                var kind = (SettingKind)(int)fixedArguments[1].Value!;
                manifest.Settings.Add($"config.{(string)fixedArguments[0].Value!} = {kind.ToString().ToLowerInvariant()} {(string)fixedArguments[2].Value!}");
                break;
            case "MatchPciAttribute":
                manifest.Matches.Add($"pci:{(ushort)fixedArguments[0].Value!:x4}:{(ushort)fixedArguments[1].Value!:x4}");
                break;
            case "MatchPciClassAttribute":
                manifest.Matches.Add($"pci-class:{(byte)fixedArguments[0].Value!:x2}:{(byte)fixedArguments[1].Value!:x2}:{(byte)fixedArguments[2].Value!:x2}");
                break;
            case "MatchUsbAttribute":
                manifest.Matches.Add($"usb:{(ushort)fixedArguments[0].Value!:x4}:{(ushort)fixedArguments[1].Value!:x4}");
                break;
            case "MatchUsbClassAttribute":
                manifest.Matches.Add($"usb-class:{(byte)fixedArguments[0].Value!:x2}:{(byte)fixedArguments[1].Value!:x2}:{(byte)fixedArguments[2].Value!:x2}");
                break;
            case "MatchAcpiAttribute":
                manifest.Matches.Add("acpi:" + (string?)fixedArguments[0].Value);
                break;
            case "MatchDeviceTreeAttribute":
                manifest.Matches.Add("dt:" + (string?)fixedArguments[0].Value);
                break;
            case "MatchBusAttribute":
                manifest.Matches.Add("bus:" + (string?)fixedArguments[0].Value);
                break;
            case "MatchFileSystemAttribute":
                manifest.Matches.Add("fs:" + (string?)fixedArguments[0].Value);
                break;
            case "MatchVolumeTypeAttribute":
                manifest.Matches.Add("fs-type:" + (string?)fixedArguments[0].Value);
                break;
        }
    }

    // "Namespace.IBlockDevice, Assembly" or "Outer+IBlockDevice" -> "IBlockDevice".
    private static string SimpleName(string serialized)
    {
        var comma = serialized.IndexOf(',');
        var name = comma >= 0 ? serialized[..comma] : serialized;
        var last = Math.Max(name.LastIndexOf('.'), name.LastIndexOf('+'));
        return last >= 0 ? name[(last + 1)..] : name;
    }

    private static string AttributeTypeName(MetadataReader metadata, CustomAttribute attribute)
    {
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                var member = metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (member.Parent.Kind != HandleKind.TypeReference)
                    return string.Empty;
                var reference = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                return metadata.GetString(reference.Namespace) + "." + metadata.GetString(reference.Name);
            case HandleKind.MethodDefinition:
                var method = metadata.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                var definition = metadata.GetTypeDefinition(method.GetDeclaringType());
                return metadata.GetString(definition.Namespace) + "." + metadata.GetString(definition.Name);
            default:
                return string.Empty;
        }
    }

    // Attribute argument types as names; the driver attributes' enums are all int-sized.
    private sealed class TypeNames : ICustomAttributeTypeProvider<string>
    {
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();

        public string GetSystemType() => "System.Type";

        public string GetSZArrayType(string elementType) => elementType + "[]";

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeDefinition(handle);
            return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var type = reader.GetTypeReference(handle);
            return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }

        public string GetTypeFromSerializedName(string name) => name;

        public PrimitiveTypeCode GetUnderlyingEnumType(string type) => PrimitiveTypeCode.Int32;

        public bool IsSystemType(string type) => type == "System.Type";
    }
}
