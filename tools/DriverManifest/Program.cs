using DotKernel.Tools.DriverManifest;

// dk-manifest <driver.dll> <output driver.manifest> <arch>[,<arch>...]  (#50)
if (args.Length != 3)
{
    Console.Error.WriteLine("usage: dk-manifest <driver.dll> <driver.manifest> <arch>[,<arch>...]");
    return 64;
}

var architectures = args[2].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
if (!ManifestReader.TryRead(args[0], architectures, out var manifest, out var error))
{
    Console.Error.WriteLine($"dk-manifest: {Path.GetFileName(args[0])}: {error}");
    return 2;
}

File.WriteAllText(args[1], manifest.Write());
return 0;
