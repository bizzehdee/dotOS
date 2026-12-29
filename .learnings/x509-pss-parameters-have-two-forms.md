# RSA-PSS in a certificate has two valid encodings

Established: 2026-12-29 (#93)

**Applies to:** `SignatureMethod.FromCertificate` in `src/User/Tls`, and anything else that recognises an algorithm by its bytes.

RFC 4055 §2.1 lets the hash's name inside the PSS parameters have a NULL behind it or nothing. Both are in use: OpenSSL 3 writes the NULL, .NET leaves it out. Code that compares the whole AlgorithmIdentifier with one known form refuses the other's certificates with `BadSignature`, though the signature is right.

Names have the same trap. RFC 5280 §7.1 lets the same text be a UTF8String in one certificate and a PrintableString in another, so a limit on names compared byte by byte would let an excluded name pass.

**Found by:** `CertificateTests` with certificates that .NET made. Test with certificates from two makers.
