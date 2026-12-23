# MCP TestLab CLI — Hızlı Başlangıç

`sentinel`, bir MCP sunucusunu kendi bilgisayarınızda ya da merkezi platformda test eden komut satırı aracıdır. Bu
rehber ilk kullanımdan CI/CD'ye kadar adım adım gider. Buradaki her komut gerçek söz dizimiyle yazılmıştır (bir test
her birini CLI'ın kendi ayrıştırıcısından geçirir); örnekler depodaki örnek projeyle (`samples/scenarios-payments`) çalışır.

Komutların çıktıları ve yardım metinleri İngilizcedir (araçlar ve CI kayıtları için her makinede aynıdır).

**İki çalışma biçimi vardır; birbirine karışmaz:**

| | Yerel çalıştırma | Merkezi çalıştırma |
|---|---|---|
| Komut | `sentinel run …` | `sentinel run … --remote` |
| Nerede çalışır | Sizin bilgisayarınızda | Platformun worker'larında |
| Ne gerekir | `sentinel.yaml` ve sunucuya erişim | Platform adresi, giriş (`sentinel login`) ve platformdaki proje |
| Sonuç | Bilgisayarınızdaki rapor dosyaları | Platformda saklanan **sürüm kanıtı** |

`--remote` yazmadığınız sürece platforma hiçbir şey gönderilmez.

## 1. Kurulum

Dört yoldan biri:

| Yol | Ne zaman |
|---|---|
| **VS Code eklentisi** | Eklenti kendi CLI'ını taşır ve editörün terminalinde `sentinel` komutunu kullanıma açar. .NET kurmanız gerekmez. |
| **Kaynaktan derleme** | `dotnet build McpSentinel.slnx` (.NET 10 SDK). Dosya: `src/hosts/McpSentinel.Cli/bin/Debug/net10.0/sentinel` |
| **ZIP** | GitHub'da deponun **Releases** sayfasından (`cli-…` adlı sürüm) işletim sisteminize uyan dosyayı indirip bir klasöre açın: `sentinel-cli-win-x64.zip`, `sentinel-cli-osx-arm64.zip` ya da `sentinel-cli-linux-x64.zip`. O bilgisayarda .NET 10 çalışma zamanı gerekir. ZIP'leri kendiniz üretmek için: `dotnet run scripts/publish-cli.cs` (`artifacts/cli/` altına yazar). Şirket içi NuGet aynası için gereken paketler: [CLI bağımlılıkları](CLI-BAGIMLILIKLAR.md) |
| **CLI imajı (CI için)** | `docker build -f deployment/docker/cli.Dockerfile -t <kayıt>/mcp-sentinel/cli:<etiket> .` |

```bash
sentinel --version
```

## 2. İlk kullanım

```bash
sentinel            # parametresiz: hızlı başlangıç özeti (bulunduğunuz projenin sunucu adlarıyla)
sentinel --help     # bütün komutlar, işlevlerine göre gruplanmış, ve çıkış kodları
```

Her komutun kendi yardımı vardır ve örneklerle biter: `sentinel run --help`, `sentinel report export --help`.
Bir komutu ya da parametreyi yanlış yazarsanız CLI doğrusunu önerir (`Did you mean '--models'?`).

Terminalde çalışırken CLI eksik bir bilgiyi sorabilir (hangi sunucu, hangi model). Bir pipeline'da ya da çıktı bir
dosyaya yönlendirildiğinde **hiçbir zaman soru sormaz**; eksik bilgiyi, vermeniz gereken parametreyle birlikte hata
olarak bildirir.

## 3. Proje dosyasını oluşturun: `sentinel init`

```bash
sentinel init                                                    # terminalde: sunucunun adresini ya da başlatma komutunu sorar
sentinel init --url https://odeme.dev.sirket.internal/mcp --auth bearer
sentinel init --server payments --command "npx -y odeme-mcp-sunucusu --stdio"
```

`init` var olan bir dosyanın üzerine asla yazmaz, yazdığı dosyayı önce kendi denetiminden geçirir ve sonraki
komutları gösterir.

## 4. `sentinel.yaml` ne işe yarar?

`sentinel.yaml` projenin tek ayar dosyasıdır: **hangi MCP sunucusu, nerede, nasıl bağlanılır** ve (isterseniz) hangi
modeller kullanılır. CLI onu komutu çalıştırdığınız klasörde ve üst klasörlerde arar (başka yerdeyse `--project YOL`).

```yaml
apiVersion: sentinel/v1
kind: Project
metadata:
  project: odeme-servisi            # merkezi platformda çalıştıracaksanız: platformdaki proje anahtarı
platform:
  url: https://sentinel.sirket.internal   # isteğe bağlı; SENTINEL_URL ya da --platform da olur
servers:
  - key: payments
    environments:
      dev:
        transport: streamable-http         # stdio | streamable-http | legacy-sse
        url: https://odeme.dev.sirket.internal/mcp
        auth: { type: bearer, token: "${secret:ODEME_TOKEN}" }   # gizli değer asla dosyaya yazılmaz
models:
  - key: local-qwen
    provider: openai-compatible
    endpoint: http://127.0.0.1:11434/v1
    model: qwen3:8b
defaults:
  environment: dev
  models: [local-qwen]
```

Dosyaları kontrol edin:

```bash
sentinel validate                       # bulunduğunuz klasördeki bütün sentinel YAML dosyaları
sentinel validate sentinel.yaml scenarios
```

Hatalar `dosya(satır,sütun): error KOD: açıklama` biçimindedir; satır ve sütun editörde doğrudan açılır.

## 5. MCP sunucusuna bağlantı

| Sunucu nasıl çalışıyor | `sentinel.yaml` içinde |
|---|---|
| Bir adreste hizmet veriyor | `transport: streamable-http` ve `url:` (eski sunucular için `legacy-sse`) |
| Bu bilgisayarda bir komutla başlıyor | `transport: stdio`, `command:` ve `args:` |

| Sunucu nasıl giriş istiyor | `auth:` | Değer nereden gelir |
|---|---|---|
| Giriş istemiyor | (yazılmaz) | |
| Sabit bir token | `{ type: bearer, token: "${secret:AD}" }` | `SENTINEL_SECRET_AD` ortam değişkeni |
| Özel bir başlık | `{ type: header, header: X-Api-Key, value: "${secret:AD}" }` | `SENTINEL_SECRET_AD` ortam değişkeni |
| Birden çok başlık | `headers: { user_token: "${secret:AD}", X-Test-User: "1001" }` | Gizli olanlar `SENTINEL_SECRET_AD`; gizli olmayan doğrudan yazılır (sayıları tırnak içine alın) |
| Bir kişinin hesabı (OAuth) | `{ type: oauth }` | `sentinel auth login` (aşağıda) |

Gizli değerler YAML'a yazılmaz. `${secret:ODEME_TOKEN}` yazdığınızda CLI değeri `SENTINEL_SECRET_ODEME_TOKEN` ortam
değişkeninden okur (kural: `SENTINEL_SECRET_` + ad). Değişken yoksa komut bunu adıyla söyler ve çıkış kodu 3 olur:

```bash
export SENTINEL_SECRET_ODEME_TOKEN=...     # gizli tutun; CI'da gizli değişken olarak tanımlayın
```

**Kısa ömürlü token'lar: değeri bir komut versin.** Token birkaç dakikada bir değişiyorsa onu elle taşımak yerine alan
komutu `sentinel.yaml` içine yazın:

```yaml
secrets:
  KULLANICI_TOKEN:                  # ${secret:KULLANICI_TOKEN} olarak kullanılır
    exec:
      command: powershell           # macOS/Linux: ./scripts/token-al.sh
      args: [-NoProfile, -ExecutionPolicy, Bypass, -File, scripts/token-al.ps1]
      timeout: 30s
```

`scripts/token-al.ps1` ekrana yalnızca token'ı yazmalıdır:

```powershell
$ErrorActionPreference = 'Stop'
$yanit = Invoke-RestMethod -Method Post -Uri 'https://token.test.example.internal/token' -UseDefaultCredentials
[Console]::Out.Write($yanit.access_token)
```

Komut yalnızca siz izin verirseniz çalışır: `sentinel run scenarios --allow-exec` (ya da `SENTINEL_ALLOW_EXEC=1`) ve
çalışmadan önce ekrana yazılır. Çalıştırma başında bir kez çalışır; sunucu token'ı reddederse bir kez daha çalışır ve
çağrı yeni token'la tekrarlanır. Aynı adlı `SENTINEL_SECRET_...` değişkeni varsa komut hiç çalışmaz. Değer hiçbir dosyaya ve
rapora yazılmaz.

**OAuth isteyen sunucular.** Bu, *test edilen MCP sunucusuna* giriştir; platforma giriş (§9) ayrı bir şeydir.

```bash
sentinel auth login --server payments             # tarayıcıda sunucunun kendi giriş sayfası açılır
sentinel auth login --url https://mcp.example.com/mcp    # sentinel.yaml olmadan
sentinel auth status --server payments
sentinel auth export --server payments            # CI ya da platform sırrı için; çıktı gizlidir
```

Giriş bilgisi yalnızca bu bilgisayarda saklanır; token'lar hiçbir çıktıya yazılmaz.

**Token'ın süresi dolarsa.** Sunucu HTTP 401 ya da 403 dönerse test sunucu hatası sayılmaz: sonucu `Errored`, kategorisi
`credentials` olur. Art arda üç testte böyle olursa çalıştırma durur ve çıkış kodu 2 olur. Sunucunuz geçersiz token'ı HTTP
200 ile ama kendi hata koduyla bildiriyorsa kodu ortama yazın: `credentialErrorCodes: [-32001]`.

## 6. Sunucuyu keşfedin: `sentinel discover`

```bash
sentinel discover --server payments
sentinel discover --server payments --env dev --sarif discovery.sarif --out discovery.json
```

Bağlanır, araçları listeler, protokol uyumluluk kurallarını ve araç tanımı denetimlerini çalıştırır. Projede tek bir
sunucu varsa `--server` yazmanız gerekmez. Sunucuya ulaşılamazsa neden, adres ve ne yapılacağı tek bir blokta yazılır.

Bir modelin araç çağırma yeteneklerini doğrulamak için (birkaç model çağrısı yapar):

```bash
sentinel probe --model local-qwen
```

## 7. Test senaryosu üretin: `sentinel generate`

```bash
sentinel coverage scenarios --server payments                 # mevcut senaryolar hangi araçları deniyor?
sentinel generate scenarios --server payments --no-llm        # yalnızca araç şemalarından hesaplanan testler
sentinel generate scenarios --server payments --model local-qwen --count 5 --out drafts
```

Üretilen dosyalar **taslaktır**: içlerindeki beklentiler `confirmed: false` taşır. Onaylanmamış bir taslak çalışır
ama **değerlendirilmez** (ne geçti ne kaldı sayılır; yalnızca taslaklardan oluşan bir çalıştırmanın çıkış kodu 2'dir).
Beklentiyi okuyun; doğruysa `confirmed: true` yapın. Mevcut dosyaların üzerine asla yazılmaz.

**Bir konuşmadan taslak.** Playground'da yaptığınız bir denemeyi teste çevirmek için konuşmanın `messages` dizisini
(OpenAI chat formatı) bir JSON dosyasına kaydedin:

```bash
sentinel import-conversation konusma.json --server payments
sentinel import-conversation konusma.json --server payments --turn 1 --out drafts
```

Kullanıcının söyledikleri testin girdisi olur; asistanın çağırdığı araçlar ve parametreler `confirmed: false` beklentilere
dönüşür. Asistanın yaptığı doğru muydu, siz karar verin; doğruysa `confirmed: true` yapın. Taslak konuşmayı olduğu gibi
içerir: paylaşmadan önce kişisel verileri çıkarın.

## 8. Yerelde çalıştırın: `sentinel run`

```bash
sentinel run scenarios
sentinel run scenarios --models local-qwen --trials 3
sentinel run scenarios --report junit:results.xml --report html:report.html
sentinel run scenarios --env test-calisan,test-yonetici         # her senaryo iki ortamda da çalışır
```

Aynı sunucuyu iki farklı kişi olarak denemek için `sentinel.yaml` içinde ona iki ortam yazın (farklı `headers` ile) ve
ikisini birden çalıştırın. Rapor sonuçları ortam bazında ayırır. `environment:` alanı olan bir senaryo yalnızca o ortamda
çalışır.

Çıktının başında neyin, nerede çalıştığı (yerel, proje, ortam, modeller), sonunda özet yer alır:

```
Summary
  Scenario runs  4
  Passed         3
  Failed         1
  Not evaluated  0
  Pass rate      75.0 % of the evaluated runs
Result: Failed — 1 of 4 scenario run(s) failed.
```

Tam sonuç her zaman `.sentinel/runs/<zaman>-<kimlik>/report.json` dosyasına yazılır (`--out-dir` ile değişir); yolu
çıktının son satırlarındadır.

**Hangi araçlar gerçekten çağrılır?** Yerel çalıştırma yalnızca sunucunun `readOnlyHint: true` ile işaretlediği araçları
çağırır. Ötekiler (işareti olmayanlar da) engellenir; engellenen çağrı içeren test geçmiş sayılmaz, `Errored` olur.
Değişiklik yapan bir aracı denemenin güvenli yolu senaryoya bir **stub** (hazır yanıt) yazmaktır: araç çağrılmaz. Aracın
gerçekten çağrılması gerekiyorsa adını o ortama `allowLiveTools: [arac_adi]` diye yazın. `isProductionLike: true` olan bir
ortamda buna izin verilmez. Çalıştırmanın başında hangi araçların çağrılabileceği ve hangilerinin engelleneceği yazılır.

**Yavaş araçlar.** Bir araç çağrısı varsayılan olarak 30 saniyede kesilir. Arka ucu beklemesi gereken sunucular için süreyi
ortama yazın: `timeouts: { toolCall: 60s }`. Aynı alan bütün proje için `defaults` altına, tek bir test için senaryonun
`evaluation` bölümüne yazılabilir; en yakındaki geçerlidir. Rapor kullanılan süreyi ve nereden geldiğini gösterir.

**Araç açıklamasını denemek.** Modelin doğru aracı bulması büyük ölçüde aracın açıklamasına bağlıdır. Yeni bir metni
sunucuyu değiştirmeden denemek için `kind: CatalogOverride` dosyası yazın ve öncekiyle karşılaştırın:

```bash
sentinel run scenarios --trials 5 --report json:once.json
sentinel regress scenarios --trials 5 --baseline once.json --catalog-override yeni-aciklama.yaml
```

Rapor her araç için doğru seçilme oranını ve test başına token farkını iki çalıştırma için yan yana gösterir. Örnek dosya:
`samples/scenarios-library/bozuk-aciklama.yaml`.

**Sunucunun talimatları.** Bazı MCP sunucuları modele yönelik bir talimat metni (`instructions`) gönderir. Asistan
uygulamanız bu metni modele iletiyorsa testlerde de iletin: `agentProfiles` altında `serverInstructions: prepend` (ya da
`append`). Yazılmazsa metin modele gösterilmez.

**Türkçe harfler.** Bir metin aranırken `İ/i` ve `I/ı` varsayılan olarak farklı harflerdir: `(?i)iade` deseni "İade"yi
bulmaz. Beklentiye `options: { ignoreCase: true, culture: tr-TR }` ekleyin. "kadın" ile "kadin" de eşit sayılsın
istiyorsanız `options: { ignoreCase: true, foldTurkish: true }` yazın.

## 9. Platforma giriş: `sentinel login`

Merkezi çalıştırma için platform sizi tanımalıdır. Panoda **Hesabım** sayfasından kişisel bir token oluşturun, sonra:

```bash
sentinel login --platform https://sentinel.sirket.internal    # token'ı sorar; yazdığınız ekranda görünmez
sentinel whoami                                               # hangi hesap, token nereden geliyor
sentinel logout                                               # bu bilgisayardaki token'ı siler
```

- `login` token'ı önce platformda doğrular, sonra yalnızca sizin okuyabildiğiniz bir dosyaya yazar
  (`~/.config/mcp-sentinel/platform-credentials.json`). Token asla `sentinel.yaml` içine yazılmaz.
- Token komut satırı parametresi olarak **verilemez** (kabuk geçmişine düşerdi). Betikler için:
  `sentinel login --token-stdin` token'ı standart girdiden okur.
- `SENTINEL_TOKEN` ortam değişkeni tanımlıysa her zaman o kullanılır; pipeline'larda `login` değil `SENTINEL_TOKEN`
  kullanın (§14).
- Token geçersiz, süresi dolmuş ya da iptal edilmişse komut bunu söyler ve çıkış kodu 4 olur: yeni bir token
  oluşturup yeniden `sentinel login` yazın.
- `logout` token'ı yalnızca bu bilgisayardan siler. Token sızdıysa panodan iptal edin.

## 10. Merkezi platformda çalıştırın: `sentinel run --remote`

Merkezi çalıştırma, senaryoları platformun worker'larında çalıştırır; sonuç platformda **sürüm kanıtı** olarak
saklanır. Üç şey gerekir:

| Gerekli | Nereden |
|---|---|
| Platform adresi | `--platform URL`, ya da `SENTINEL_URL` ortam değişkeni, ya da `sentinel.yaml` içinde `platform.url` |
| Giriş | `sentinel login` (§9), ya da `SENTINEL_TOKEN` ortam değişkeni (kişisel token ya da proje → CI token'ı) |
| Proje | `sentinel.yaml` içindeki `metadata.project`, platformdaki proje anahtarıdır |

```bash
sentinel run scenarios --remote --wait
sentinel run scenarios --remote --wait --report junit:results.xml
sentinel run --remote --wait --dataset gold --gate release --baseline last-release
```

- Çıktı önce **nereye** gönderildiğini (platform, proje, sunucu, ortam, modeller), sonra çalıştırmanın kimliğini ve
  panodaki bağlantısını, ardından ilerlemeyi ve her senaryonun sonucunu yazar.
- `--wait` olmadan komut çalıştırmayı başlatır ve bağlantısını yazar; `--wait` ile sonucu bekler, yazdırır, `--report`
  dosyalarını yazar ve **çıkış kodu çalıştırmanın sonucu olur**.
- `--dataset ANAHTAR[@SÜRÜM]` ve `--suite ANAHTAR` dosya yerine platformdaki onaylı veri setini ya da test setini
  çalıştırır.
- `--wait`, `--platform`, `--suite` ve `--dataset` `--remote` olmadan reddedilir: yerel bir komut yanlışlıkla merkezi
  çalıştırma başlatamaz.
- Beklerken Ctrl+C'ye basarsanız merkezi çalıştırma da iptal edilir (çıkış kodu 130).

Senaryo dosyalarını platformla eşitlemek için: `sentinel sync status`, `sentinel sync pull`, `sentinel sync push`.

## 11. Regresyon ve referans (baseline)

```bash
sentinel run scenarios --report json:baseline/report.json           # referans rapor
sentinel regress scenarios --baseline baseline/report.json          # yeniden çalıştır ve karşılaştır
sentinel compare baseline/report.json current/report.json           # hiçbir şey çalıştırmadan iki raporu karşılaştır
```

Karşılaştırma yeni hataları, düzelenleri, süregelenleri ve araç kataloğundaki bozucu değişiklikleri ayrı ayrı sayar.
Merkezi çalıştırmada `--baseline` bir dosya değil, tamamlanmış bir çalıştırmanın kimliği ya da veri setinin referans
etiketidir.

## 12. Kalite eşiği (Quality Gate)

Kalite eşiği, "bu sonuçla sürüm çıkabilir mi?" sorusunun kurallarıdır. Yerelde bir dosyadır:

```yaml
apiVersion: sentinel/v1
kind: QualityGatePolicy
metadata: { key: release, title: Sürüm eşiği, version: 1 }
spec:
  rules:
    - { id: selection, metric: toolSelectionAccuracy, op: ">=", value: 0.95, scope: each-target }
    - { id: execution, metric: executionSuccessRate, op: ">=", value: 0.99 }
    - { id: no-new-failures, metric: newFailures, op: "==", value: 0 }
    - { id: reliability, metric: erroredRate, op: "<=", value: 0 }
```

```bash
sentinel run scenarios --gate gates/release.yaml --baseline baseline/report.json
sentinel regress scenarios --baseline baseline/report.json --gate gates/release.yaml
sentinel compare baseline/report.json current/report.json --gate gates/release.yaml
```

- "Yeni hata yok" (`newFailures`) gibi karşılaştırma kuralları bir referans rapor ister. `--baseline` vermeden
  çalıştırırsanız eşik o kural için **karar veremez** ve çıkış kodu 2 olur; çıktı hangi kuralın neye ihtiyaç
  duyduğunu yazar (`newFailures needs a baseline (--baseline)`).

- Eşik varsa çıkış kodunu **eşik** belirler: geçti 0, kaldı 1, karar verilemedi 2. Başarısız bir eşik hiçbir zaman 0
  döndürmez.
- Merkezi çalıştırmada `--gate` bir dosya yolu değil, platformdaki bir politikanın **anahtarıdır**; yazılmazsa veri
  setinin eşiği ya da projenin varsayılan politikası uygulanır.

## 13. Raporlar

`--report BİÇİM:YOL` her çalıştırma komutunda birden çok kez yazılabilir. Yazılan her dosyanın yolu çıktıda görünür.

| Biçim | Ne için |
|---|---|
| `json` | Tam sonuç; `regress` ve `compare` bunu okur |
| `junit` | CI'ın test sonuçları ekranı |
| `md` | Pull request yorumu, özet |
| `html` | Tek dosyalık, tarayıcıda açılan rapor |
| `sarif` | Protokol ve araç tanımı bulguları (kod tarama ekranları) |

Bitmiş bir merkezi çalıştırmanın raporlarını sonradan almak için:

```bash
sentinel report export --execution <çalıştırma-kimliği> --report junit:results.xml --report html:report.html
```

## 14. CI/CD

CLI bir pipeline'da hiçbir zaman soru sormaz ve renk kullanmaz:

- Girdi ya da çıktı yönlendirilmişse ya da bir CI değişkeni (`CI`, `TF_BUILD`, `GITLAB_CI`, `GITHUB_ACTIONS`…) varsa
  seçim sorulmaz; eksik bilgi hata olarak bildirilir.
- Renkler yalnızca terminalde açıktır. `NO_COLOR=1` ya da `--no-color` ile her yerde kapanır.
- Terminalde çalışan adım tek bir satırda, geçen süreyle birlikte gösterilir ve iş bitince silinir; uzun satırlar
  terminalin genişliğine göre alt satıra, sütunu bozmadan devam eder. Bir pipeline'da (ya da çıktı bir dosyaya
  yönlendirildiğinde) bunların hiçbiri yapılmaz: her adım kendi satırında, düz metin olarak yazılır.
- Çıktı her makinede aynıdır (işletim sisteminin dil ayarından bağımsız).
- Token `SENTINEL_TOKEN` gizli değişkeniyle verilir (bir CI token'ı); `sentinel login` kişinin kendi bilgisayarı içindir.

**Çıkış kodları** (yerel ve merkezi çalıştırmada aynı anlam):

| Kod | Anlam |
|---|---|
| 0 | Geçti |
| 1 | Kaldı: bir senaryo ya da kalite eşiği başarısız |
| 2 | Değerlendirilemedi: altyapı, model sağlayıcı ya da harness hatası; hiçbir senaryonun değerlendirilememesi |
| 3 | Geçersiz girdi: dosyalar, parametreler, yapılandırma; yanlış yazılmış bir komut |
| 4 | Giriş ya da yetki sorunu (token, OAuth) |
| 5 | Platforma ulaşılamadı |
| 130 | İptal edildi |

Hazır şablonlar `deployment/ci/` altındadır (Azure DevOps ve GitLab; Jenkins ve GitHub Actions aynı komutu çağırır):

```bash
sentinel run --remote --wait --dataset gold --env test --server-version "$BUILD_ID" \
  --report junit:results.xml --report md:summary.md
```

Yerel (platformsuz) bir CI adımı için:

```bash
sentinel validate && sentinel regress scenarios --baseline baseline/report.json --gate gates/release.yaml --report junit:results.xml
```

## 15. Sık karşılaşılan hatalar

Hatalar ne olduğunu, neyle ilgili olduğunu, ne yapılacağını ve aranabilir bir kodu söyler:

```
Connection: FAILED — Could not establish an MCP session (streamable-http): Connection refused (127.0.0.1:8080)
  Server: payments · environment: dev
  Address: http://127.0.0.1:8080/mcp
  Possible causes: the server is not running; the address, port or command is wrong; the server needs a sign-in that is missing or was refused.
  Fix: check that the server is running and that its entry in sentinel.yaml (url or command) is right. --verbose shows more.
  Code: MCP_CONNECTION_FAILED
```

| Durum | Ne yapmalı |
|---|---|
| `Secret '…' is not available` | Mesajdaki ortam değişkenini tanımlayın (`SENTINEL_SECRET_<AD>`) |
| `Could not start the server process` (`SERVER_NOT_STARTED`) | `sentinel.yaml` içindeki `command` yanlış ya da program kurulu değil. Çıkış kodu 2'dir |
| `Project file not found` (`PROJECT_NOT_FOUND`) | Komutu proje klasöründe çalıştırın, `--project YOL` verin ya da `sentinel init` ile dosyayı oluşturun |
| `… already exists: nothing was changed` (`PROJECT_EXISTS`) | `init` var olan dosyayı değiştirmez; dosyayı düzenleyin ya da `--project` ile başka bir ad verin |
| `No scenario files found` (`NO_SCENARIOS`) | Senaryo klasörünü yazın: `sentinel run scenarios`; yoksa `sentinel generate` |
| `Option '--server' is required` (`SERVER_REQUIRED`) | Projede birden çok sunucu var: mesajdaki adlardan birini `--server` ile verin |
| `Unrecognized option …  Did you mean …?` | Yazım hatası; önerilen parametreyi kullanın. Çıkış kodu 3'tür |
| `No token` / `Not signed in` (`NOT_SIGNED_IN`) | `sentinel login` ile giriş yapın ya da `SENTINEL_TOKEN` tanımlayın |
| `The platform refused the token (401)` | Token bilinmiyor, süresi dolmuş ya da iptal edilmiş: panodan yenisini oluşturup yeniden `sentinel login` |
| `The platform at … is unreachable` (`PLATFORM_UNREACHABLE`) | `SENTINEL_URL` ve ağı kontrol edin. Mesaj sertifikadan söz ediyorsa kurumunuzun kök sertifikasını bilgisayara güvenilir olarak ekleyin. Sertifika denetimi kapatılamaz |
| Beklenmeyen bir hata | Komutu `--verbose` ile yeniden çalıştırın: teknik ayrıntı (hata türü, nedenler, yığın) görünür |

Token'lar ve gizli değerler hiçbir hata mesajına ya da `--verbose` çıktısına yazılmaz.
