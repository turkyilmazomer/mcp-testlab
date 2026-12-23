# Key rotation

## Key ring certificate (Data Protection)

The key ring (`ops.DataProtectionKeys`) holds the keys that protect sessions and stored secrets; each key is
encrypted with the key ring certificate. ASP.NET Core rotates the keys themselves automatically; the **certificate** is
rotated by operators, before it expires (an expired certificate stops the Api at startup with a message saying so).

1. Issue a new RSA certificate with private key (PKCS#12) from the enterprise PKI; escrow it.
2. Make the new certificate the current one and keep the old one as a previous certificate, so keys written before
   still decrypt:
   - Helm: add the new `.pfx` and password to the Api Secret as `keyring.pfx` / `keyring-password`, put the old ones
     under new keys and list them in `api.previousKeyringCertificates: [{pfxKey: keyring-2025.pfx, passwordKey: keyring-2025-password}]`.
   - Other hosts: `Sentinel:DataProtection:CertificatePath` / `CertificatePassword` (new) and
     `Sentinel:DataProtection:PreviousCertificates:0:Path` / `Password` (old).
3. Roll the Api. New keys are protected with the new certificate; old keys remain readable.
4. Keep the previous certificate configured for as long as keys protected by it may still be needed (sessions: hours;
   stored secrets: until every secret has been written again — `PUT API/projects/{p}/secrets/{name}` re-encrypts).
   **Compromised certificate:** after step 3, write every secret value again (rotate them at their source first),
   then remove the previous certificate and roll the Api; sessions protected by old keys end.

## IdP client secrets

- Dashboard client (`Sentinel:Authentication:ClientSecret`): create the new secret in the IdP, update the Api Secret
  (`oidc-client-secret`), roll the Api, then revoke the old secret in the IdP.
- Worker clients (`client-secret` in the worker Secret, per pool if pools use their own client): same order, rolling
  one pool at a time. A worker whose secret was revoked cannot obtain new tokens; once its current access token expires
  (the IdP's token lifetime) it can no longer call the Api.

## Database logins

Change the password of the application or migrator login (DBA), update `connection-string` in the corresponding
Secret, roll the Api (or the next migration Job picks it up).
