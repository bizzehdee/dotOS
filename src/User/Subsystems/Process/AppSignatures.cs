using DotKernel.Crypto;
using DotKernel.Processes;
using DotKernel.User.Runtime;

namespace DotKernel.ProcessSubsystem
{
    /// <summary>
    /// The check before an app starts (#59): <c>&lt;app&gt;.sig</c> must be a record signed by the build key
    /// (<c>dotkernel-build.pub</c> in the initrd) that names the app, kind <c>App</c>, and covers its ELF and its
    /// <c>&lt;app&gt;.manifest</c>, as <c>dk-sign</c> wrote it. In user mode with <see cref="DriverSignature"/>, as Device
    /// checks drivers.
    /// </summary>
    internal sealed class AppSignatures
    {
        private const string KeyMember = "dotkernel-build.pub";
        private const int MaxElfBytes = 32 * 1024 * 1024;
        private const int MaxSmallBytes = 64 * 1024;

        private readonly P384PublicKey _key;

        private AppSignatures(P384PublicKey key) => _key = key;

        /// <summary>The checker with the key in <paramref name="archive"/>, the initrd; null when it holds none, and then no app starts.</summary>
        public static AppSignatures Load(ProgramArchive archive)
        {
            var bytes = archive.Read(KeyMember, MaxSmallBytes);
            if (bytes == null)
                return null;
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                chars[i] = (char)bytes[i];
            var key = P384PublicKey.FromPem(new string(chars));
            return key == null ? null : new AppSignatures(key);
        }

        /// <summary>Why <paramref name="app"/> in <paramref name="archive"/> may not start, or null when its signature holds.</summary>
        public string Failure(ProgramArchive archive, string app)
        {
            var elf = archive.Read(app, MaxElfBytes);
            var record = archive.Read(app + ".sig", MaxSmallBytes);
            var manifest = archive.Read(app + ".manifest", MaxSmallBytes);
            if (elf == null || record == null || manifest == null)
                return "it lacks its signature or manifest";
            return DriverSignature.Failure(elf, manifest, record, _key, app, "App");
        }
    }
}
