# Testing an MCP server that needs a person's sign-in

Some MCP servers act for a person: they answer `401` and publish OAuth 2.1 metadata (RFC 9728), and every call needs
that person's sign-in. Sentinel supports them with `auth: { type: oauth }` (ADR-022). This sample shows the steps; replace
`https://mcp.example.com/mcp` and the scope `catalog:read` in `sentinel.yaml` with your server's values. The development
fixture server started with `--oauth` behaves like such a server and is used by the automated tests.

## Steps

```bash
cd samples/oauth-mcp-server
sentinel auth login --server partner     # open the link shown, sign in, approve the requested scopes
sentinel discover   --server partner --out discovery.json --sarif discovery.sarif
```

Discovery runs the protocol conformance rules and the tool lint, and lists the tools. Next, write scenarios for the
read-only tools: the dashboard's Scenario Wizard, or `sentinel generate --server partner` for AI drafts, which a person
must review before they count as tests. Then run them:

```bash
sentinel run scenarios/ --report html:report.html --report junit:junit.xml
```

## Rules

- **Read-only and least privilege.** Request only the scopes your tests need. Scopes that expose a person's bookings,
  profile or other personal data put that data into traces — avoid them.
  - The environment is production-like, so a tool runs only if the server marks it read-only.
  - Tools that create, change or delete are never called.
- **Central runs (platform, ADR-022):**
  1. Run `sentinel auth export --server partner` (or, with no `sentinel.yaml`, the `--url` commands the server's page in
     the dashboard shows) and store the output as a project secret, e.g. `PARTNER_OAUTH`.
  2. Bind the secret to the `public` environment.
  3. Set `auth: { type: oauth, scopes: [catalog:read], refreshToken: ${secret:PARTNER_OAUTH} }`.
  4. Add a network rule for the server's host and port (e.g. `mcp.example.com:443`) to the worker pool.
  5. Then run `sentinel auth logout` and `auth login` again locally: the exported credential belongs to the platform now.

  Use a dedicated test account, agreed with the server's owner, before you use a person's sign-in for shared runs.
- **Signing out.** `sentinel auth logout --server partner` removes the token from this machine. Also revoke the access on
  the server's account page.
