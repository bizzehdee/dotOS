using DotKernel.TrustedRoots;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: dk-roots <certdata.txt> <list>");
    return 2;
}

try
{
    var roots = CertData.Read(File.ReadLines(args[0]));
    File.WriteAllBytes(args[1], RootsFile.Write(roots));
    Console.WriteLine($"{roots.Count} trusted authorities");
    return 0;
}
catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("dk-roots: " + problem.Message);
    return 1;
}
