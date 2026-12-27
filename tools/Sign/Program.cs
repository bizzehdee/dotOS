using DotKernel.Tools.Sign;

// dk-sign keygen | sign <image> <il.dll> <kind> <name> [--manifest <driver.manifest>]
//         | verify <image> <image.sig> <public-key.pem> [--manifest <driver.manifest>]
//         | package <package> <name> <version> <architecture>=<image>... [resources=<directory>]  (#45, #50, #78)
if (args.Length == 1 && args[0] == "keygen")
{
    var directory = Signer.KeyDirectory();
    Console.WriteLine($"build key {Signer.EnsureKey(directory)} in {directory}");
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
    File.Copy(Path.Combine(directory, Signer.PublicKeyFile), Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "dotkernel-build.pub"), overwrite: true);
    return 0;
}

if (args.Length == 4 && args[0] == "verify")
{
    var failure = Signer.VerificationFailure(args[1], File.ReadAllText(args[2]), File.ReadAllText(args[3]), manifest);
    Console.WriteLine(failure == null ? "verified" : "not verified: " + failure);
    return failure == null ? 0 : 1;
}

// A package (#78) of programs that `sign` signed, and optionally of a directory of resources.
if (args.Length >= 5 && args[0] == "package")
{
    var files = new List<PackagedFile>();
    foreach (var pair in args[4..])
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
            files.Add(Packager.Program(what, path, args[2]));
            continue;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            files.Add(new PackagedFile("any", "resources/" + Path.GetRelativePath(path, file).Replace('\\', '/'), File.ReadAllBytes(file)));
    }

    File.WriteAllBytes(args[1], Packager.Pack("App", args[2], args[3], files, Signer.KeyDirectory()));
    return 0;
}

Console.Error.WriteLine("usage: dk-sign keygen | sign <image> <il.dll> <kind> <name> [--manifest <path>] | verify <image> <image.sig> <public-key.pem> [--manifest <path>] | package <package> <name> <version> <architecture>=<image>... [resources=<directory>]");
return 64;
