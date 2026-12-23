// Builds a platform-specific VSIX (ARCHITECTURE §11, ADR-013): the extension's JavaScript, the sentinel-v1 schemas and a
// self-contained single-file CLI for the target, so developers need no .NET SDK. A VSIX is a zip with a manifest; no
// packaging tool is needed (and none is added to the supply chain).
//   node scripts/package.mjs [target]     target: darwin-arm64 | darwin-x64 | linux-x64 | linux-arm64 | win32-x64 (default: this machine)
import { execFileSync } from "node:child_process";
import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync, readdirSync, existsSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const repo = resolve(root, "..");
const rids = { "darwin-arm64": "osx-arm64", "darwin-x64": "osx-x64", "linux-x64": "linux-x64", "linux-arm64": "linux-arm64", "win32-x64": "win-x64" };
const target = process.argv[2] ?? `${process.platform}-${process.arch}`;
const rid = rids[target];
if (!rid) throw new Error(`Unknown target '${target}': one of ${Object.keys(rids).join(", ")}.`);
const pkg = JSON.parse(readFileSync(join(root, "package.json"), "utf8"));
const stage = join(root, ".vsix", target);
rmSync(stage, { recursive: true, force: true });
const ext = join(stage, "extension");
mkdirSync(ext, { recursive: true });

execFileSync("npx", ["--no", "--", "tsc", "-p", root], { stdio: "inherit", cwd: root });
execFileSync("dotnet", ["publish", join(repo, "src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj"), "-c", "Release", "-r", rid, "--self-contained",
  "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-o", join(ext, "bin")], { stdio: "inherit" });
for (const f of readdirSync(join(ext, "bin"))) if (f.endsWith(".pdb")) rmSync(join(ext, "bin", f));
cpSync(join(root, "out"), join(ext, "out"), { recursive: true });
cpSync(join(repo, "schemas", "sentinel-v1"), join(ext, "schemas"), { recursive: true });
const manifest = { ...pkg };
delete manifest.devDependencies;
delete manifest.scripts;
writeFileSync(join(ext, "package.json"), JSON.stringify(manifest, null, 2));
writeFileSync(join(ext, "README.md"), readFileSync(join(root, "README.md"), "utf8"));

const escape = (s) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
writeFileSync(join(stage, "extension.vsixmanifest"), `<?xml version="1.0" encoding="utf-8"?>
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Language="en-US" Id="${escape(pkg.name)}" Version="${escape(pkg.version)}" Publisher="${escape(pkg.publisher)}" TargetPlatform="${escape(target)}"/>
    <DisplayName>${escape(pkg.displayName)}</DisplayName>
    <Description xml:space="preserve">${escape(pkg.description)}</Description>
    <Categories>${escape(pkg.categories.join(","))}</Categories>
    <Properties>
      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="${escape(pkg.engines.vscode)}"/>
      <Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="workspace"/>
    </Properties>
  </Metadata>
  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code"/></Installation>
  <Dependencies/>
  <Assets>
    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/>
    <Asset Type="Microsoft.VisualStudio.Services.Content.Details" Path="extension/README.md" Addressable="true"/>
  </Assets>
</PackageManifest>
`);
writeFileSync(join(stage, "[Content_Types].xml"), `<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension=".json" ContentType="application/json"/><Default Extension=".js" ContentType="application/javascript"/>
  <Default Extension=".md" ContentType="text/markdown"/><Default Extension=".vsixmanifest" ContentType="text/xml"/>
  <Default Extension=".exe" ContentType="application/octet-stream"/><Default Extension=".dll" ContentType="application/octet-stream"/>
  <Default Extension=".dylib" ContentType="application/octet-stream"/><Default Extension=".so" ContentType="application/octet-stream"/>
  <Override PartName="/extension/bin/sentinel" ContentType="application/octet-stream"/>
</Types>
`);
const vsix = join(root, `${pkg.name}-${pkg.version}-${target}.vsix`);
rmSync(vsix, { force: true });
execFileSync("zip", ["-q", "-r", "-X", vsix, "."], { cwd: stage, stdio: "inherit" });
if (!existsSync(vsix)) throw new Error("No VSIX was written.");
console.log(`Written ${vsix}`);
