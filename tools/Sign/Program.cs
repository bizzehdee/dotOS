using DotKernel.Tools.Sign;

// dk-sign keygen | sign <image> <il.dll> <kind> <name> | verify <image> <image.sig> <public-key.pem>  (#45)
if (args.Length == 1 && args[0] == "keygen")
{
    var directory = Signer.KeyDirectory();
    Console.WriteLine($"build key {Signer.EnsureKey(directory)} in {directory}");
    return 0;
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
    File.WriteAllText(args[1] + ".sig", Signer.Sign(args[1], args[4], args[3], directory));
    File.Copy(Path.Combine(directory, Signer.PublicKeyFile), Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "dotkernel-build.pub"), overwrite: true);
    return 0;
}

if (args.Length == 4 && args[0] == "verify")
{
    var failure = Signer.VerificationFailure(args[1], File.ReadAllText(args[2]), File.ReadAllText(args[3]));
    Console.WriteLine(failure == null ? "verified" : "not verified: " + failure);
    return failure == null ? 0 : 1;
}

Console.Error.WriteLine("usage: dk-sign keygen | sign <image> <il.dll> <kind> <name> | verify <image> <image.sig> <public-key.pem>");
return 64;
