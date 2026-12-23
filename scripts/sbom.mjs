// Software bill of materials (CycloneDX 1.6 JSON), one per shipped component, from what the build actually resolved:
// NuGet packages from `dotnet list <project> package --include-transitive` (restored assets) with licences and SHA-512
// hashes from the local package cache, npm packages from package-lock.json (runtime dependencies reachable from the
// workspace that ships them). No network access. Fails when a package has no version, hash or licence information.
// Run after `dotnet restore` and `npm ci`:  node scripts/sbom.mjs [output-dir]   (default artifacts/sbom)
import { execFileSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const out = process.argv[2] ?? join(root, "artifacts", "sbom");
const version = JSON.parse(readFileSync(join(root, "vscode-extension", "package.json"), "utf8")).version;
const cache = process.env.NUGET_PACKAGES ?? join(homedir(), ".nuget", "packages");
const lock = JSON.parse(readFileSync(join(root, "package-lock.json"), "utf8"));

/** Shipped components: the .NET project they are built from, and the npm workspace whose runtime packages they embed. */
const components = [
  { name: "mcp-sentinel-api", project: "src/platform/McpSentinel.Api/McpSentinel.Api.csproj", workspace: "dashboard", note: "Api image with the dashboard" },
  { name: "mcp-sentinel-worker", project: "src/hosts/McpSentinel.Worker/McpSentinel.Worker.csproj" },
  { name: "mcp-sentinel-migrator", project: "src/platform/McpSentinel.Infrastructure/McpSentinel.Infrastructure.csproj", note: "EF Core migrations bundle" },
  { name: "mcp-sentinel-cli", project: "src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj" },
  { name: "mcp-sentinel-vscode", project: "src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj", workspace: "vscode-extension", note: "VSIX with the embedded CLI" },
];

const problems = [];
const hex = (base64) => Buffer.from(base64, "base64").toString("hex");

function nugetPackages(project) {
  const json = execFileSync("dotnet", ["list", join(root, project), "package", "--include-transitive", "--format", "json"], { encoding: "utf8", maxBuffer: 64 << 20 });
  const found = new Map();
  for (const p of JSON.parse(json).projects ?? [])
    for (const f of p.frameworks ?? [])
      for (const pkg of [...(f.topLevelPackages ?? []), ...(f.transitivePackages ?? [])])
        found.set(`${pkg.id}@${pkg.resolvedVersion}`, { id: pkg.id, version: pkg.resolvedVersion });
  if (found.size === 0) problems.push(`${project}: no packages listed (run dotnet restore first)`);
  return [...found.values()].map(({ id, version: v }) => {
    const dir = join(cache, id.toLowerCase(), v.toLowerCase());
    const component = { type: "library", "bom-ref": `pkg:nuget/${id}@${v}`, name: id, version: v, purl: `pkg:nuget/${id}@${v}`, scope: "required" };
    const sha = join(dir, `${id.toLowerCase()}.${v.toLowerCase()}.nupkg.sha512`);
    if (existsSync(sha)) component.hashes = [{ alg: "SHA-512", content: hex(readFileSync(sha, "utf8").trim()) }];
    else problems.push(`${id} ${v}: no package hash in the cache`);
    const nuspec = join(dir, `${id.toLowerCase()}.nuspec`);
    if (existsSync(nuspec)) {
      const text = readFileSync(nuspec, "utf8");
      const expression = /<license\s+type="expression"[^>]*>([^<]+)<\/license>/.exec(text)?.[1]?.trim();
      const url = /<licenseUrl>([^<]+)<\/licenseUrl>/.exec(text)?.[1]?.trim();
      const file = /<license\s+type="file"[^>]*>([^<]+)<\/license>/.exec(text)?.[1]?.trim();
      if (expression) component.licenses = [{ expression }];
      else if (url) component.licenses = [{ license: { name: file ? `see ${file}` : "see URL", url } }];
      else if (file) component.licenses = [{ license: { name: `see ${file} in the package` } }];
      else problems.push(`${id} ${v}: no licence in the nuspec`);
    } else problems.push(`${id} ${v}: nuspec not in the cache`);
    return component;
  });
}

/** Runtime (non-dev) packages reachable from a workspace's dependencies, resolved the way Node does through the lock. */
function npmPackages(workspace) {
  const resolve = (from, name) => {
    for (let dir = from; ; dir = dir.includes("node_modules/") ? dir.slice(0, dir.lastIndexOf("node_modules/")).replace(/\/$/, "") : "") {
      const candidate = `${dir ? `${dir}/` : ""}node_modules/${name}`;
      if (lock.packages[candidate]) return candidate;
      if (!dir) return null;
    }
  };
  const seen = new Set();
  const queue = Object.keys(lock.packages[workspace]?.dependencies ?? {}).map((name) => [workspace, name]);
  while (queue.length) {
    const [from, name] = queue.shift();
    const path = resolve(from, name);
    if (!path) { problems.push(`${workspace}: ${name} is not in package-lock.json`); continue; }
    if (seen.has(path)) continue;
    seen.add(path);
    let meta = lock.packages[path];
    if (meta.link) {   // our own workspace package (first party): not a component, but its dependencies ship
      seen.delete(path);
      if (seen.has(meta.resolved)) continue;
      seen.add(meta.resolved);
      meta = lock.packages[meta.resolved];
    }
    for (const dep of Object.keys({ ...meta.dependencies, ...meta.optionalDependencies })) queue.push([path, dep]);
  }
  return [...seen].filter((path) => path.includes("node_modules/")).map((path) => {
    const meta = lock.packages[path];
    const name = path.slice(path.lastIndexOf("node_modules/") + "node_modules/".length);
    const purl = `pkg:npm/${name.startsWith("@") ? `%40${name.slice(1)}` : name}@${meta.version}`;
    const component = { type: "library", "bom-ref": purl, name, version: meta.version, purl, scope: "required" };
    const integrity = /^sha512-(.+)$/.exec(meta.integrity ?? "")?.[1];
    if (integrity) component.hashes = [{ alg: "SHA-512", content: hex(integrity) }];
    else problems.push(`${name} ${meta.version}: no sha512 integrity in package-lock.json`);
    if (typeof meta.license === "string") component.licenses = [{ expression: meta.license }];
    else problems.push(`${name} ${meta.version}: no licence in package-lock.json`);
    return component;
  });
}

mkdirSync(out, { recursive: true });
for (const c of components) {
  const packages = [...nugetPackages(c.project), ...(c.workspace ? npmPackages(c.workspace) : [])];
  const unique = [...new Map(packages.map((p) => [p["bom-ref"], p])).values()].sort((a, b) => a["bom-ref"].localeCompare(b["bom-ref"]));
  const bom = {
    bomFormat: "CycloneDX",
    specVersion: "1.6",
    serialNumber: `urn:uuid:${randomUUID()}`,
    version: 1,
    metadata: {
      timestamp: new Date().toISOString().replace(/\.\d+Z$/, "Z"),
      tools: { components: [{ type: "application", name: "mcp-sentinel scripts/sbom.mjs" }] },
      component: { type: "application", "bom-ref": c.name, name: c.name, version, ...(c.note ? { description: c.note } : {}) },
    },
    components: unique,
  };
  writeFileSync(join(out, `${c.name}.cdx.json`), JSON.stringify(bom, null, 2) + "\n");
  console.log(`${c.name}: ${unique.length} components`);
}
if (problems.length) {
  console.error(`\nSBOM incomplete:\n  ${problems.join("\n  ")}`);
  process.exit(1);
}
console.log(`\nSBOMs written to ${out}`);
