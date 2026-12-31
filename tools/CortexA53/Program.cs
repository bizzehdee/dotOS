using DotOS.CortexA53;

// dk-a53 <image>...: changes each linked arm64 image in place, so that no Cortex-A53 stumbles over it (#244).
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: dk-a53 <image>...");
    return 2;
}

foreach (var path in args)
{
    try
    {
        var image = File.ReadAllBytes(path);
        if (CortexA53Errata.Fix(image) != 0)
            File.WriteAllBytes(path, image);
    }
    catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidDataException)
    {
        Console.Error.WriteLine($"error: {path}: {failure.Message}");
        return 1;
    }
}

return 0;
