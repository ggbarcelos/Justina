# Test data-protection certificate

`JustinaDataProtectionTest.pfx` is a test-only certificate used to exercise encrypted
ASP.NET Core Data Protection key-ring persistence. Its private key and password are
intentionally non-secret and must never be used outside tests. The password is
`justina-test-only`.

The test projects copy the PFX to their output directory and load it for isolated
temporary key rings. Keeping the PFX avoids runtime self-signed certificate creation.
On macOS, .NET imports a PFX private key through a temporary Keychain object and removes
it after use; `EphemeralKeySet` is unsupported on that platform. The key ring itself is
still persisted and encrypted with this certificate.
