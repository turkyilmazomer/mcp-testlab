# Kısa ömürlü token isteyen bir sunucuyla örnek proje

Üye hesabıyla çalışan bir kütüphane sunucusunu taklit eden [örnek sunucuya](../fixture-mcp-server-library) karşı çalışan
küçük bir proje: kısa ömürlü kullanıcı token'ı, iki kimlik (üye ve okuma grubu sorumlusu), okuma yapan araçlar canlı, veri
değiştiren araçlar hazır yanıtlı (stub). Kişiler ve sayılar uydurmadır. Gerçek model gerekmez; sahte bir model kullanılır.

## Çalıştırma

Depo kökünde, bir pencerede sunucuyu başlatın:

```bash
dotnet run --project samples/fixture-mcp-server-library -- --http --port 5199 --test-mode --slow-ms 3000
```

Başka bir pencerede:

```bash
dotnet build src/hosts/McpSentinel.Cli
cd samples/scenarios-library
S=../../src/hosts/McpSentinel.Cli/bin/Debug/net10.0/sentinel

$S discover --env test-uye --allow-exec
$S run senaryolar --env test-uye,test-sorumlu --allow-exec --report html:rapor.html
$S run beklenen-hatalar --allow-exec
```

`--allow-exec`, token'ı alan komuta (`secrets` bölümü) izin verir. PowerShell ile alma örneği: `scripts/token-al.ps1`.

## Açıklama deneyi

Bir aracın açıklamasını sunucuyu değiştirmeden denemek için `CatalogOverride` dosyası kullanılır. `bozuk-aciklama.yaml`
ödünç hakkı aracının açıklamasını bilerek bozar; testlerin bunu yakalaması gerekir:

```bash
$S run senaryolar --allow-exec --report json:temel.json
$S regress senaryolar --baseline temel.json --catalog-override bozuk-aciklama.yaml --allow-exec     # çıkış kodu 1
```

## Beklenen sonuç

| Klasör | Sonuç |
|---|---|
| `senaryolar/` | Hepsi `Passed`, çıkış kodu 0. Ortamı yazılı senaryolar yalnızca o ortamda, ötekiler iki ortamda da çalışır |
| `beklenen-hatalar/suresi-dolmus-token.yaml` | `Errored`, kategori `credentials`: token geçersizse sunucu suçlanmaz |
| `beklenen-hatalar/yavas-arac.yaml` | `Failed`, kategori `server-timeout`: sunucu 3 sn'de yanıt verir, senaryo 0,5 sn tanır |

`curl http://127.0.0.1:5199/fixture/state` sunucunun sayaçlarını gösterir. Bütün bu çalıştırmalardan sonra `writes` 0
kalmalıdır: hiçbir test veri değiştirmedi.
