using System;
using DotOS.Crypto;

namespace DotOS.Tests.Crypto
{
    /// <summary>
    /// Published vectors (#108), which run on the host and in the guest: the messages of NIST's examples for FIPS 180-4, and RFC 4231's seven
    /// cases for HMAC, the fifth of which has only the start of each tag. Since #93 also encryption, HKDF, key agreement and signatures.
    /// </summary>
    public static class CryptoVectors
    {
        // A message, and its SHA-256, SHA-384 and SHA-512.
        private static readonly string[][] Hashes =
        {
            new[]
            {
                "",
                "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
                "38b060a751ac96384cd9327eb1b1e36a21fdb71114be07434c0cc7bf63f6e1da274edebfe76f65fbd51ad2f14898b95b",
                "cf83e1357eefb8bdf1542850d66d8007d620e4050b5715dc83f4a921d36ce9ce47d0d13c5d85f2b0ff8318d2877eec2f63b931bd47417a81a538327af927da3e",
            },
            new[]
            {
                "abc",
                "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
                "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7",
                "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
            },
            new[]
            {
                "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq",
                "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1",
                "3391fdddfc8dc7393707a65b1b4709397cf8b1d162af05abfe8f450de5f36bc6b0455a8520bc4e6f5fe95b1fe3c8452b",
                "204a8fc6dda82f0a0ced7beb8e08a41657c16ef468b228a8279be331a703c33596fd15c13b1b07f9aa1d3bea57789ca031ad85c7a71dd70354ec631238ca3445",
            },
            new[]
            {
                "abcdefghbcdefghicdefghijdefghijkefghijklfghijklmghijklmnhijklmnoijklmnopjklmnopqklmnopqrlmnopqrsmnopqrstnopqrstu",
                "cf5b16a778af8380036ce59e7b0492370b249b11e8f07a51afac45037afee9d1",
                "09330c33f71147e83d192fc782cd1b4753111b173b3b05d22fa08086e3b0f712fcc7c71a557e2db966c3e9fa91746039",
                "8e959b75dae313da8cf4f72814fc143f8f7779c6eb9f7fa17299aeadb6889018501d289e4900f7e4331b99dec4b5433ac7d329eeb6dd26545e96e55b874be909",
            },
        };

        // Key, data, and the tags with SHA-256, SHA-384 and SHA-512.
        private static readonly string[][] Tags =
        {
            new[]
            {
                "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b",
                "4869205468657265",
                "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7",
                "afd03944d84895626b0825f4ab46907f15f9dadbe4101ec682aa034c7cebc59cfaea9ea9076ede7f4af152e8b2fa9cb6",
                "87aa7cdea5ef619d4ff0b4241a1d6cb02379f4e2ce4ec2787ad0b30545e17cdedaa833b7d6b8a702038b274eaea3f4e4be9d914eeb61f1702e696c203a126854",
            },
            new[]
            {
                "4a656665",
                "7768617420646f2079612077616e7420666f72206e6f7468696e673f",
                "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843",
                "af45d2e376484031617f78d2b58a6b1b9c7ef464f5a01b47e42ec3736322445e8e2240ca5e69e2c78b3239ecfab21649",
                "164b7a7bfcf819e2e395fbe73b56e0a387bd64222e831fd610270cd7ea2505549758bf75c05a994a6d034f65f8f0e6fdcaeab1a34d4a6b4b636e070a38bce737",
            },
            new[]
            {
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd",
                "773ea91e36800e46854db8ebd09181a72959098b3ef8c122d9635514ced565fe",
                "88062608d3e6ad8a0aa2ace014c8a86f0aa635d947ac9febe83ef4e55966144b2a5ab39dc13814b94e3ab6e101a34f27",
                "fa73b0089d56a284efb0f0756c890be9b1b5dbdd8ee81a3655f83e33b2279d39bf3e848279a722c806b485a47e67c807b946a337bee8942674278859e13292fb",
            },
            new[]
            {
                "0102030405060708090a0b0c0d0e0f10111213141516171819",
                "cdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcdcd",
                "82558a389a443c0ea4cc819899f2083a85f0faa3e578f8077a2e3ff46729665b",
                "3e8a69b7783c25851933ab6290af6ca77a9981480850009cc5577c6e1f573b4e6801dd23c4a7d679ccf8a386c674cffb",
                "b0ba465637458c6990e5a8c5f61d4af7e576d97ff94b872de76f8050361ee3dba91ca5c11aa25eb4d679275cc5788063a5f19741120c4f2de2adebeb10a298dd",
            },
            new[]
            {
                "0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c0c",
                "546573742057697468205472756e636174696f6e",
                "a3b6167473100ee06e0c796c2955552b",
                "3abf34c3503b2a23a46efc619baef897",
                "415fad6271580a531d4179bc891d87a6",
            },
            new[]
            {
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "54657374205573696e67204c6172676572205468616e20426c6f636b2d53697a65204b6579202d2048617368204b6579204669727374",
                "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54",
                "4ece084485813e9088d2c63a041bc5b44f9ef1012a2b588f3cd11f05033ac4c60c2ef6ab4030fe8296248df163f44952",
                "80b24263c7c1a3ebb71493c1dd7be8b49b46d1f41b4aeec1121b013783f8f3526b56d037e05f2598bd0fd2215d6a1e5295e64f73f63f0aec8b915a985d786598",
            },
            new[]
            {
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                "5468697320697320612074657374207573696e672061206c6172676572207468616e20626c6f636b2d73697a65206b657920616e642061206c6172676572207468616e20626c6f636b2d73697a6520646174612e20546865206b6579206e6565647320746f20626520686173686564206265666f7265206265696e6720757365642062792074686520484d414320616c676f726974686d2e",
                "9b09ffa71b942fcb27635fbcd5b0e944bfdc63644f0713938a7f51535c3a35e2",
                "6617178e941f020d351e2f254e8fd32c602420feb0b8fb9adccebb82461e99c5a678cc31e799176d3860e6110c46523e",
                "e37b6a775dc87dbaa4dfa9f96e5e3ffddebd71f8867289865df5a32d20cdc944b6022cac3c4982b10d5eeb55c3e4de15134676fb6de0446065c97440fa8c6a58",
            },
        };

        // For each: which, the key, the nonce, what is associated, the text, and the text encrypted with its tag. RFC 8439 §2.8.2, and cases 4 and 16 of the paper on GCM.
        private static readonly string[][] Encrypted =
        {
            new[]
            {
                "ChaCha20-Poly1305",
                "808182838485868788898a8b8c8d8e8f909192939495969798999a9b9c9d9e9f",
                "070000004041424344454647",
                "50515253c0c1c2c3c4c5c6c7",
                "4c616469657320616e642047656e746c656d656e206f662074686520636c617373206f66202739393a204966204920636f756c64206f6666657220796f75206f"
                + "6e6c79206f6e652074697020666f7220746865206675747572652c2073756e73637265656e20776f756c642062652069742e",
                "d31a8d34648e60db7b86afbc53ef7ec2a4aded51296e08fea9e2b5a736ee62d63dbea45e8ca9671282fafb69da92728b1a71de0a9e060b2905d6a5b67ecd3b36"
                + "92ddbd7f2d778b8c9803aee328091b58fab324e4fad675945585808b4831d7bc3ff4def08e4b7a9de576d26586cec64b61161ae10b594f09e26a7e902ecbd060"
                + "0691",
            },
            new[]
            {
                "AES-128-GCM",
                "feffe9928665731c6d6a8f9467308308",
                "cafebabefacedbaddecaf888",
                "feedfacedeadbeeffeedfacedeadbeefabaddad2",
                "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39",
                "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e0915bc94fbc"
                + "3221a5db94fae95ae7121a47",
            },
            new[]
            {
                "AES-256-GCM",
                "feffe9928665731c6d6a8f9467308308feffe9928665731c6d6a8f9467308308",
                "cafebabefacedbaddecaf888",
                "feedfacedeadbeeffeedfacedeadbeefabaddad2",
                "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39",
                "522dc1f099567d07f47f37a32a84427d643a8cdcbfe5c0c97598a2bd2555d1aa8cb08e48590dbb3da7b08b1056828838c5f61e6393ba7a0abcc9f66276fc6ece"
                + "0f4e1768cddf8853bb2d551b",
            },
        };

        // A secret, a salt, an info, the key made of the first two, and what is made of that; all with SHA-256. RFC 5869 A.1 and A.3.
        private static readonly string[][] Derived =
        {
            new[]
            {
                "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b",
                "000102030405060708090a0b0c",
                "f0f1f2f3f4f5f6f7f8f9",
                "077709362c2e32df0ddc3f0dc47bba6390b6c73bb50f9c3122ec844ad7c2b3e5",
                "3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865",
            },
            new[]
            {
                "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b",
                "",
                "",
                "19ef24a32c717b167f33a91d6f648bdf96596776afdb6377ac434c1c293ccb04",
                "8da4e775a563c18f715f802a063c5a31b8a11f5c5ee1879ec3454e5f3c738d2d9d201395faa4b61a96c8",
            },
        };

        // RFC 7748 §6.1: one side's private key, the other's public one, and what both have.
        private static readonly string[] Agreed =
        {
            "77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a",
            "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f",
            "4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742",
        };

        // RFC 8032 §7.1, the third: the private key, the public one, the message and its signature.
        private static readonly string[] Signed =
        {
            "c5aa8df43f9f837bedb7442f31dcb7b166d38535076f094b85ce3a2e0b4458f7",
            "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025",
            "af82",
            "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a",
        };

        // RFC 6979 A.2.5: a key of P-256, and its signature of "sample" with SHA-256.
        private static readonly string[] SignedP256 =
        {
            "60fed4ba255a9d31c961eb74c6356d68c049b8923b61fa6ce669622e60f29fb6",
            "7903fe1008b8bc99a41ae9e95628bc64f2f1b20c2d7e9f5177a3c294d4462299",
            "efd48b2aacb6a8fd1140dd9cd45e81d69d2c877b56aaf991c34d0ea84eaf3716f7cb1c942d657c41d436c7a1b6e29f65f3e900dbb9aff4064dc4ab2f843acda8",
        };

        // Made with OpenSSL for this test: a modulus of 2048 bits, and the signatures of "DotKernel" with SHA-256, PKCS #1 v1.5 and PSS. Its private key is gone.
        private static readonly string[] SignedRsa =
        {
            "96629751e0cad0540dc6fc28db8165c91a905992c9cf7929e350d99cd3bdbdfe7c91a7245c0a2c538d377912308a2646c43181afc4cf065fd0e87a86ca79a582"
            + "672bb51bf51fc1d9bc3fa7a67d6f9e072d1c4921ddd7525f3956bc589ae67391ce7f21fc3ea1c7a361a6ad3fdab59fc0295de12d3882eb7b83a53f49765667c3"
            + "724b62fead0f84b0c26f8ed220c6c5a656515bcf294b8cbe0433345f3304dbccb55938da257d36975834ec1fc9deb065345145bf268049579d894dc14e4a5e59"
            + "bb2d3e6dedbb264da37b9dc91aad957952b2892770473c29e6e680b3b1af27c0591d7d0910b44158b0ffc9038638f71b6dcdd924b29c7e90b5a21ed7eee1b303",
            "502b9d581013b5bab47ecd050288cb73172122a9d9c9ca4a8d466f03747e06d5a97f2c2b6d3653a65e7b05d0a5784f49beaf8eef38011f7e11cbcbf361c564d1"
            + "f451eabe3bd0aab7f3fbc345fbb777b27589193a45b4fd8e4d692cd5f7ea12f83c7aef32d12a23b25c22f5cc0ad1ba2c0eebd2a16c2307f66cfb0aa5cd308f22"
            + "1af9c9e0ab24a3816a7096f00171672070a88795607fb4a8d20793fee612e9f22141963a57c497f5add9ee38779f9b884431418a7829bc8a4c8589a87a55046e"
            + "dfa38b1efce31f8a283eb20f60f2ce309f011f26e4ffdfdb2c7273d4f1806daeb5dc042261e42ceee3fb219e4b51cb6e50325c01c3bdca85a144a474dbd69476",
            "6e418e358bc930c62fa0be7c59ffbbdd3b0db7055d737cb6df541740a12a06d60b28545e5f4f2999c8b10f8ba3405ab3f73784635b4875280f353411fedbbaee"
            + "d517ee87118a01230e200fdd600537581aff48010e00700b4f2e79430f751259b25ede8b84bc1e45b4abb5aaacb02ab98a81a7b4ff95151a12896201969fa260"
            + "a2624eebd85bef4930dfc4d245a1091b3d59cfd02748a43879d4a14658c1044038a2523ec6fc97d513a552f8b46c74d2be62730608b2b366b2b99fc4426d354d"
            + "359973fb9691a4eddef21d92d397b18525500f34a79ac2382973ffd7e7abc1ea4075d80bf5dfb1f0b4a00a5dadc98c99621601079384065f27a06cd8d0cd98e4",
        };

        /// <summary>Which vector the library gets wrong; empty when none.</summary>
        public static string FirstFailure()
        {
            for (var i = 0; i < Hashes.Length; i++)
            {
                var message = new byte[Hashes[i][0].Length];
                for (var j = 0; j < message.Length; j++)
                    message[j] = (byte)Hashes[i][0][j];
                if (Encodings.ToHex(Sha256.Hash(message)) != Hashes[i][1] || Encodings.ToHex(Sha384.Hash(message)) != Hashes[i][2]
                    || Encodings.ToHex(Sha512.Hash(message)) != Hashes[i][3])
                    return $"hash {i + 1}";
            }

            for (var i = 0; i < Tags.Length; i++)
            {
                var key = FromHex(Tags[i][0]);
                var data = FromHex(Tags[i][1]);
                if (!Is(HmacSha256.Tag(key, data), Tags[i][2]) || !Is(HmacSha384.Tag(key, data), Tags[i][3]) || !Is(HmacSha512.Tag(key, data), Tags[i][4]))
                    return $"HMAC {i + 1}";
                var tag = HmacSha256.Tag(key, data);
                if (!HmacSha256.Verifies(key, data, tag))
                    return $"HMAC {i + 1}'s own tag";
                tag[tag.Length - 1] ^= 1;
                if (HmacSha256.Verifies(key, data, tag))
                    return $"HMAC {i + 1}'s changed tag";
            }

            for (var i = 0; i < Encrypted.Length; i++)
            {
                var each = Encrypted[i];
                var key = FromHex(each[1]);
                Aead aead = i == 0 ? ChaCha20Poly1305.Create(key)! : AesGcm.Create(key)!;
                var output = new byte[each[5].Length / 2];
                if (!aead.TrySeal(FromHex(each[2]), FromHex(each[3]), FromHex(each[4]), output) || !Is(output, each[5]))
                    return each[0];
                var text = new byte[output.Length - Aead.TagBytes];
                if (!aead.TryOpen(FromHex(each[2]), FromHex(each[3]), output, text) || !Is(text, each[4]))
                    return each[0] + " back";
                output[0] ^= 1;
                if (aead.TryOpen(FromHex(each[2]), FromHex(each[3]), output, text))
                    return each[0] + " changed";
            }

            for (var i = 0; i < Derived.Length; i++)
            {
                var key = Hkdf.Extract(HashKind.Sha256, FromHex(Derived[i][1]), FromHex(Derived[i][0]));
                var output = new byte[Derived[i][4].Length / 2];
                if (!Is(key, Derived[i][3]) || !Hkdf.TryExpand(HashKind.Sha256, key, FromHex(Derived[i][2]), output) || !Is(output, Derived[i][4]))
                    return $"HKDF {i + 1}";
            }

            var agreed = X25519.Agree(FromHex(Agreed[0]), FromHex(Agreed[1]));
            if (agreed == null || !Is(agreed, Agreed[2]))
                return "X25519";
            var signature = Ed25519.Sign(FromHex(Signed[0]), FromHex(Signed[2]));
            if (signature == null || !Is(signature, Signed[3]) || !Ed25519.Verify(FromHex(Signed[1]), FromHex(Signed[2]), signature)
                || Ed25519.Verify(FromHex(Signed[1]), FromHex(Signed[2] + "00"), signature))
                return "Ed25519";
            if (!P256.Verify(Sha256.Hash(Ascii("sample")), FromHex(SignedP256[2]), FromHex(SignedP256[0]), FromHex(SignedP256[1])))
                return "P-256";
            var digest = Sha256.Hash(Ascii("DotKernel"));
            var rsa = RsaPublicKey.Create(FromHex(SignedRsa[0]), new byte[] { 1, 0, 1 });
            if (rsa == null || !rsa.VerifiesPkcs1(HashKind.Sha256, digest, FromHex(SignedRsa[1])) || !rsa.VerifiesPss(HashKind.Sha256, digest, FromHex(SignedRsa[2]))
                || rsa.VerifiesPss(HashKind.Sha256, digest, FromHex(SignedRsa[1])))
                return "RSA";

            // RFC 7693, appendix A, and RFC 9106, section 5.3.
            var hash = new byte[Blake2b.MaxHashBytes];
            var hasher = new Blake2b(hash.Length);
            hasher.Append(Ascii("abc"));
            hasher.Finish(hash);
            if (!Is(hash, "ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d1"
                + "7d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923"))
                return "BLAKE2b";
            var password = new byte[32];
            password.AsSpan().Fill(1);
            var argon = new byte[32];
            var isHashed = Argon2id.TryHash(password, FromHex("02020202020202020202020202020202"), 32, 3, 4, argon, FromHex("0303030303030303"), FromHex("040404040404040404040404"));
            if (!isHashed || !Is(argon, "0d640df58d78766c08c037a34a8b53c9d01ef0452d75b65eb52520e96b01e659"))
                return "Argon2id";
            return string.Empty;
        }

        private static byte[] Ascii(string text)
        {
            var bytes = new byte[text.Length];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)text[i];
            return bytes;
        }

        private static bool Is(byte[] tag, string hex) => Encodings.ToHex(tag).StartsWith(hex);

        private static byte[] FromHex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(Digit(hex[2 * i]) << 4 | Digit(hex[2 * i + 1]));
            return bytes;
        }

        private static int Digit(char digit) => digit <= '9' ? digit - '0' : digit - 'a' + 10;
    }
}
