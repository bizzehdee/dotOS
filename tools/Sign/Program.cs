using DotOS.Tools.Sign;

// dk-sign keygen | sign <image> <il.dll> <kind> <name> [--manifest <driver.manifest>]
//         | verify <image> <image.sig> <public-key.pem> [--manifest <driver.manifest>]
//         | package <package> <name> <version> <architecture>=<image>... [resources=<directory>]
//         | driver <file> <name> <image>
//         | index <directory> <name> <number> [days]
//         | seal <ESP directory> <limine.conf> <output directory> | efivars <empty store> <output>  (#45, #50, #78, #80, #92, #106)
if (args.Length == 1 && args[0] == "keygen")
{
    var directory = Signer.KeyDirectory();
    Console.WriteLine($"build key {Signer.EnsureKey(directory)} in {directory}");
    SecureBoot.EnsureKey(directory);
    return 0;
}

// What a disk needs to start with Secure Boot (#106), and a virtual machine's variables with our certificate in them.
if (args is ["seal", var esp, var config, var output])
{
    SecureBoot.EnsureKey(Signer.KeyDirectory());
    SecureBoot.Seal(esp, config, output, Signer.KeyDirectory());
    File.WriteAllBytes(Path.Combine(output, SecureBoot.CertificateFile), SecureBoot.Certificate(Signer.KeyDirectory()));
    return 0;
}

if (args is ["efivars", var emptyStore, var filledStore])
{
    SecureBoot.EnsureKey(Signer.KeyDirectory());
    File.WriteAllBytes(filledStore, FirmwareVariables.WithCertificate(File.ReadAllBytes(emptyStore), SecureBoot.Certificate(Signer.KeyDirectory())));
    return 0;
}

// A trailing "--manifest <path>" (#50): the driver's manifest, which the signature also covers.
string? manifest = null;
if (args.Length >= 3 && args[^2] == "--manifest")
{
    manifest = args[^1];
    args = args[..^2];
}

if (args.Length == 5 && args[0] == "sign")
{
    var refusal = Signer.RefusalReason(args[2], args[3]);
    if (refusal != null)
    {
        Console.Error.WriteLine($"dk-sign: will not sign {args[4]}: {refusal}");
        return 2;
    }

    var directory = Signer.KeyDirectory();
    Signer.EnsureKey(directory);
    File.WriteAllText(args[1] + ".sig", Signer.Sign(args[1], args[4], args[3], directory, manifest));
    File.Copy(Path.Combine(directory, Signer.PublicKeyFile), Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "dotos-build.pub"), overwrite: true);
    return 0;
}

if (args.Length == 4 && args[0] == "verify")
{
    var failure = Signer.VerificationFailure(args[1], File.ReadAllText(args[2]), File.ReadAllText(args[3]), manifest);
    Console.WriteLine(failure == null ? "verified" : "not verified: " + failure);
    return failure == null ? 0 : 1;
}

// A driver (#80) that `sign` signed, as the file that it is in /System/Drivers.
if (args.Length == 4 && args[0] == "driver")
{
    File.WriteAllBytes(args[1], Packager.Driver("", args[3], args[2]).Content);
    return 0;
}

// A package (#78) of programs that `sign` signed, and optionally of a directory of resources.
if (args.Length >= 5 && args[0] == "package")
{
    var files = new List<PackagedFile>();
    var kinds = new HashSet<string>();
    var isDebugBuild = args[^1] == "--debug-build";
    foreach (var pair in isDebugBuild ? args[4..^1] : args[4..])
    {
        var equals = pair.IndexOf('=');
        if (equals <= 0)
        {
            Console.Error.WriteLine($"dk-sign: '{pair}' is not <architecture>=<image> or resources=<directory>");
            return 64;
        }

        var (what, path) = (pair[..equals], pair[(equals + 1)..]);
        if (what != "resources")
        {
            var kind = Packager.KindOf(path);
            kinds.Add(kind);
            files.Add(kind == "Driver" ? Packager.Driver(what, path, args[2]) : Packager.Program(what, path, args[2]));
            continue;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            files.Add(new PackagedFile("any", "resources/" + Path.GetRelativePath(path, file).Replace('\\', '/'), File.ReadAllBytes(file)));
    }

    if (kinds.Count != 1 || kinds.Single() is not ("App" or "Driver"))
    {
        Console.Error.WriteLine($"dk-sign: a package is of apps or of drivers, and these are: {string.Join(", ", kinds)}");
        return 2;
    }

    File.WriteAllBytes(args[1], Packager.Pack(kinds.Single(), args[2], args[3], files, Signer.KeyDirectory(), isDebugBuild));
    return 0;
}

// A package of a whole system (#166), from the tree of files that the image's disks have.
if (args is ["system", var systemPackage, var systemVersion, var tree, var systemConfig])
{
    try
    {
        SecureBoot.EnsureKey(Signer.KeyDirectory());
        File.WriteAllBytes(systemPackage, Packager.System(systemVersion, tree, File.ReadAllText(systemConfig), Signer.KeyDirectory()));
        return 0;
    }
    catch (InvalidDataException problem)
    {
        Console.Error.WriteLine("dk-sign: " + problem.Message);
        return 2;
    }
}

// The index of a repository (#92) with all packages in a directory, which that directory gets.
if (args.Length is 4 or 5 && args[0] == "index" && uint.TryParse(args[3], out var number) && uint.TryParse(args.ElementAtOrDefault(4) ?? "30", out var days) && days is > 0 and < 3650)
{
    try
    {
        var packages = Directory.EnumerateFiles(args[1], "*.dkpkg").Order(StringComparer.Ordinal).ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
        File.WriteAllBytes(Path.Combine(args[1], "index"), Packager.Index(args[2], number, DateTimeOffset.UtcNow.AddDays(days), packages, Signer.KeyDirectory()));
        return 0;
    }
    catch (InvalidDataException problem)
    {
        Console.Error.WriteLine("dk-sign: " + problem.Message);
        return 2;
    }
}

Console.Error.WriteLine("usage: dk-sign keygen | sign <image> <il.dll> <kind> <name> [--manifest <path>] | verify <image> <image.sig> <public-key.pem> [--manifest <path>] | package <package> <name> <version> <architecture>=<image>... [resources=<directory>] [--debug-build] | driver <file> <name> <image> | system <package> <version> <ESP directory> <limine.conf> | index <directory> <name> <number> [days] | seal <ESP directory> <limine.conf> <output directory> | efivars <empty store> <output>");
return 64;
