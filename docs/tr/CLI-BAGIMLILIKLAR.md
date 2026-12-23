# MCP TestLab CLI — NuGet bağımlılıkları

CLI'ı kaynaktan derlemek için NuGet kaynağından yalnızca aşağıdaki **21 paket** gerekir. Şirket içi bir NuGet
aynası kullanıyorsanız ayna sorumlusundan bu listeyi, bu sürümlerle isteyin. "Doğrudan" sütunu, paketi CLI'ın ya da
motorun kendisinin mi istediğini gösterir; ötekiler bu paketlerin kendi bağımlılıklarıdır ve onlar da gereklidir.

| Paket | Sürüm | Doğrudan |
|---|---|---|
| Corvus.Regex.Ecma262 | 1.0.15 | hayır |
| Corvus.Text.Json | 5.8.15 | hayır |
| Corvus.Text.Json.Validator | 5.8.15 | evet |
| Meziantou.Framework.JsonPath | 3.0.16 | evet |
| Microsoft.Extensions.AI.Abstractions | 10.11.0 | hayır |
| Microsoft.Extensions.Configuration | 10.0.16 | hayır |
| Microsoft.Extensions.Configuration.Abstractions | 10.0.16 | hayır |
| Microsoft.Extensions.Configuration.Binder | 10.0.16 | hayır |
| Microsoft.Extensions.DependencyInjection | 10.0.16 | hayır |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.16 | hayır |
| Microsoft.Extensions.Logging | 10.0.16 | hayır |
| Microsoft.Extensions.Logging.Abstractions | 10.0.16 | evet |
| Microsoft.Extensions.Logging.Configuration | 10.0.16 | hayır |
| Microsoft.Extensions.Logging.Console | 10.0.16 | evet |
| Microsoft.Extensions.Options | 10.0.16 | hayır |
| Microsoft.Extensions.Options.ConfigurationExtensions | 10.0.16 | hayır |
| Microsoft.Extensions.Primitives | 10.0.16 | hayır |
| ModelContextProtocol.Core | 2.4.1 | evet |
| NodaTime | 3.3.1 | hayır |
| System.CommandLine | 3.0.1 | evet |
| YamlDotNet | 18.1.2 | evet |

Liste, boş bir NuGet önbelleği ve yalnızca bu paketleri içeren yerel bir kaynakla CLI derlenerek denendi (macOS, .NET
SDK 10.0.301). Bir paket eklenir, çıkar ya da sürümü değişirse bir test (`CliDependencyListTests`) bu belge
güncellenene kadar başarısız olur. Listeyi yeniden üretmek için:

```bash
dotnet list src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj package --include-transitive
```

## Derleme

```bash
dotnet publish src/hosts/McpSentinel.Cli/McpSentinel.Cli.csproj -c Release -o sentinel-cli
```

Gerekenler: .NET 10 SDK ve yukarıdaki paketler. Node, Docker ve veritabanı gerekmez.

- **Başka bir platform için derlemek** (örneğin macOS'ta `win-x64`) bir paket daha ister:
  `Microsoft.NETCore.App.Host.<platform>`. SDK yalnızca kendi platformununkini yanında getirir. Bu paket yoksa komuta
  `-p:UseAppHost=false` ekleyin; o zaman `sentinel.exe` üretilmez ve CLI `dotnet sentinel.dll` ile çalışır.
- **Testleri de çalıştırmak** (`scripts/ci-cli.ps1`, `scripts/ci-cli.sh`) bu listede olmayan paketler ister (xUnit,
  ArchUnitNET, MCP SDK'nın sunucu paketleri). CLI'ı kullanmak için bunlar gerekmez.

## Hazır ZIP

`dotnet run scripts/publish-cli.cs` komutu `artifacts/cli/` altına üç dosya yazar: `sentinel-cli-win-x64.zip`,
`sentinel-cli-osx-arm64.zip` ve `sentinel-cli-linux-x64.zip`. ZIP'in açıldığı bilgisayarda .NET 10 çalışma zamanı
(runtime) kurulu olmalıdır; NuGet erişimi gerekmez. Hazır ZIP'i bir şirket bilgisayarında kullanmadan önce kurumunuzun
onayını alın.
