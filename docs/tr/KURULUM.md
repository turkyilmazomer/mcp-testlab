# MCP TestLab — Kurulum Rehberi

Bu rehber MCP TestLab'ı kendi şirketinize kurmak için gerekenleri sade bir dille anlatır. Bilmediğiniz terimler için
[Terimler Sözlüğü](SOZLUK.md)'ne, kurulumdan sonra ürünü kullanmak için [Kullanım Rehberi](KULLANIM.md)'ne bakın.
Ayrıntılı teknik bilgi İngilizce belgelerdedir: [DEPLOYMENT.md](../DEPLOYMENT.md) ve [SECURITY.md](../SECURITY.md).

> **Durum notu (2026-12-20):** Ürün geliştirme ortamında baştan sona test edildi. Tek bilgisayar paketi macOS'ta
> baştan sona, Windows'ta kurulum, başlatma, giriş ve keşif adımlarıyla çalıştırıldı. Şirket kurulumu (5. bölüm) henüz
> hiçbir şirketin gerçek ortamına yapılmadı: Helm chart, giriş sistemi (IdP) olmadan, bilgisayardaki tek makineli bir
> deneme Kubernetes'ine (kind) gerçek imajlarla kuruldu ve çalıştı; giriş sistemiyle birlikte ve OpenShift'te henüz
> denenmedi. İlk gerçek kurulumda bu rehberdeki adımları bir test ortamında deneyin.

## Önce: hangi kurulum?

Üç kurulum biçimi vardır ve **üçünde de çalışan program aynıdır**: aynı pano, aynı Api, aynı worker, aynı veritabanı
şeması. Kurulduktan sonra ürün her birinde aynı biçimde kullanılır ([Kullanım Rehberi](KULLANIM.md)). Fark, programın
çevresindedir.

| | Tek bilgisayar (paket) | Geliştirme denemesi (Docker) | Şirket kurulumu (sunucu) |
|---|---|---|---|
| Ne zaman | Bir kişi kendi bilgisayarında deneyecek ya da çalışacaksa; Docker kurulamıyorsa | Ürünü hızlıca görmek ya da geliştirmek için | Ekip ortak kullanacaksa; testler CI'dan çalışacaksa |
| Gerekenler | .NET 10, var olan bir SQL Server ve RabbitMQ | Docker Desktop, .NET 10 SDK | Kubernetes ya da Docker sunucuları, şirketin SQL Server'ı, RabbitMQ'su, sertifikaları |
| Panoya kim erişir | Yalnızca o bilgisayarı kullanan kişi | Yalnızca o bilgisayarı kullanan kişi | Ağdaki herkes, verilen rollerle |
| Giriş | Ürünün kendi hesapları | Deneme giriş sistemi ve ürünün kendi hesapları | Şirket hesabı, ürünün kendi hesapları ya da ikisi |
| Bu rehberde | 2b. bölüm; adım adım: [TEK-BILGISAYAR.md](TEK-BILGISAYAR.md) | 2. bölüm | 3–6. bölümler |

Farkların tamamı ve kullanırken ne anlama geldikleri: [Belgeler](README.md#tek-ürün-üç-kurulum-biçimi).

Başlarken sayfasındaki hazır örnek, kurulumun Api'ye bildirdiği örnek sunucuya bağlanır
(`Sentinel__Example__ServerUrl`). Tek bilgisayar paketi ve geliştirme kurulumu bunu kendiliğinden ayarlar. Şirket
kurulumunda bu ayar boştur ve sayfa örneği sunmaz.

Onay kuralı da bir kurulum ayarıdır: `Sentinel__Scenarios__FourEyes` açıkken (varsayılan) bir testi yazan ya da en son
düzenleyen kişi onu onaylayamaz; ikinci bir kişi onaylar. Tek bilgisayar paketi bu ayarı kapalı başlatır, çünkü orada
tek kişi vardır ve pano onayı tek adımda sunar. Tek bilgisayarda kuralı açmak için ayar dosyasına (`settings.local.json`)
`"FourEyes": true` yazıp yeniden başlatın.

## 1. Parçalar

| Parça | Ne işe yarar | Nereden |
|---|---|---|
| **Api** | Panoyu sunar, istekleri karşılar, işleri kuyruğa koyar | Ürünün `api` imajı |
| **Worker** | Testleri çalıştırır; MCP sunucularına bağlanan tek parça | Ürünün `worker` imajı |
| **Migrator** | Veritabanı şemasını kurar ve günceller | Ürünün `migrator` imajı |
| **SQL Server** | Tüm veriler (2022 ya da üstü) | Şirketin SQL Server'ı |
| **RabbitMQ** | İşleri Api'den worker'lara taşır | Şirketin ya da ürünle birlikte kurulan RabbitMQ |
| **Giriş sistemi (IdP)** | İsteğe bağlı: Entra ID, Okta, Google, Keycloak… | Şirketin kendi sistemi — yoksa ürünün dahili hesapları |

## 2. Hızlı deneme: geliştirme ortamı (tek bilgisayar)

Gerekenler: Docker Desktop (en az 8 GB bellek ayrılmış), .NET 10 SDK, `openssl`.

```bash
cd deployment/compose
./setup.sh                    # bir kez: rastgele şifreler (.env) ve sertifikalar (.local/)
docker compose up --build -d  # ilk açılış uzun sürer
```

Sonra tarayıcıda **https://localhost:18443** adresini açın. Sertifika uyarısı almamak için `.local/ca.crt` dosyasını
bilgisayarınıza güvenilir sertifika olarak ekleyin (ya da uyarıyı kabul edin).

Giriş sayfasında iki yol vardır; şifreler `.env` dosyasındadır. Hangi hesabın hangi yoldan girdiğine dikkat edin:

- **Deneme giriş sistemi (Keycloak), "Şirket hesabıyla giriş yap" düğmesi:** düğmeye basın ve açılan Keycloak
  sayfasında `alice` (`ALICE_PASSWORD`, ilk yönetici) ya da `bob` (`BOB_PASSWORD`, rolsüz) ile girin. Bu hesaplar
  sayfadaki kullanıcı adı ve şifre formunda **çalışmaz**: form yalnızca MCP TestLab'ın kendi (yerel) hesaplarını tanır.
- **Kullanıcı adı ve şifre formu (yerel hesaplar):** `admin` ve `LOCAL_ADMIN_PASSWORD` yalnızca sistemde henüz hiç
  platform yöneticisi yokken çalışır. Giren kişi ilk yönetici olur ve hemen yeni bir şifre belirler. `alice` daha önce
  giriş yaptıysa yönetici zaten odur ve `admin` hesabı oluşmaz. O durumda yerel hesapları Alice
  **Yönetim → Kişiler → Kullanıcılar → Yeni kullanıcı** ile oluşturur.

Ardından **Başlarken** sayfasındaki "Örneği kur ve çalıştır" düğmesiyle örnek bir testi uçtan uca çalıştırabilirsiniz.

Sıfırlamak için: `docker compose down -v` (veritabanını siler) ve `./setup.sh --force` (yeni şifreler).

## 2b. Docker olmadan, tek bilgisayarda (Windows, macOS ya da Linux)

Docker kuramadığınız bir bilgisayarda (örneğin şirket bilgisayarı) Api, pano ve bir worker doğrudan .NET programı olarak
çalışır. Veritabanı olarak **var olan bir SQL Server** kullanılır. İki küçük program işi yapar: biri hazırlar, biri
başlatır. Bu yol deneme ve tek kişilik kullanım içindir; ekipçe kullanılacak kalıcı kurulum için 5. bölüme bakın.

> **Durum notu (2026-12-20):** Bu yol macOS'ta baştan sona çalıştırıldı (kurulum, başlatma, token isteyen bir yapay
> zekâ servisiyle yazdırılan ve modelle çalıştırılan test). Windows'ta hazır paketle kurulum, başlatma, giriş ve bir
> sunucunun keşfi çalıştırıldı.

**Kurulumu ilk kez yapıyorsanız bu bölüm yerine [Tek bilgisayara kurulum ve ilk test: adım adım](TEK-BILGISAYAR.md)
belgesini izleyin:** hazır paketle kurulumu ve ilk testi, her adımda ne görmeniz gerektiğiyle anlatır. Bu bölüm aynı
kurulumun depodan (kaynak koddan) yapılışını ve ayrıntılarını verir.

**Bilgisayarda olması gerekenler:**

| Ne | Neden | Not |
|---|---|---|
| .NET 10 SDK | Api'yi, worker'ı ve kurulum programlarını çalıştırır | `dotnet --version` |
| Node.js 22 ya da üstü | Panoyu derler | Yalnızca kurulum sırasında gerekir |
| SQL Server 2022 ya da üstü | Tüm veriler | Developer ya da Express sürümü yeter. Daha eski sürümde kurulum bunu söyleyip durur |
| RabbitMQ | Testleri worker'a taşır; onsuz worker başlamaz | Aşağıya bakın |
| İnternet (yalnızca kurulumda) | Paketler nuget.org ve npm'den iner | Şirket ağı engelliyorsa şirketin iç paket depoları gerekir |

**RabbitMQ'yu Windows'a kurmak:** önce Erlang, sonra RabbitMQ kurulur
([resmî anlatım](https://www.rabbitmq.com/docs/install-windows)). Erlang yönetici hesabıyla kurulmalıdır. Kurulumdan
sonra RabbitMQ bir Windows hizmeti olarak kendiliğinden başlar ve 5672 numaralı portu dinler; başka bir ayar gerekmez
(hazır gelen `guest` kullanıcısı yalnızca aynı bilgisayardan bağlanabilir, bu kurulum için yeterlidir). Chocolatey
kullanıyorsanız: `choco install rabbitmq`.

**1. Hazırlayın** (deponun klasöründe; ilk seferde birkaç dakika sürer):

```
dotnet run deployment/standalone/setup.cs -- --sql "Server=localhost;Integrated Security=True;TrustServerCertificate=True"
```

`--sql`, SQL Server'a nasıl bağlanılacağını söyler. Yukarıdaki örnek, bilgisayardaki SQL Server'a Windows hesabınızla
bağlanır. Adlandırılmış bir kopya için `Server=localhost\SQLEXPRESS`, SQL kullanıcısı için
`User ID=…;Password=…` yazın. Veritabanı adı vermezseniz `Sentinel` adlı bir veritabanı oluşturulur; hesabınızın
veritabanı oluşturma yetkisi olmalıdır. RabbitMQ başka bir adresteyse: `--rabbitmq amqp://kullanıcı:şifre@adres:5672/`.
Pano 8443 numaralı portta açılır; başka bir port için `--port`.

Program sırayla şunları yapar ve her adımı yazar: gerekenleri denetler; sertifikaları ve şifreleri
`deployment/standalone/.local/` klasöründe üretir; veritabanını oluşturur ya da günceller; panoyu, Api'yi ve worker'ı
derler. Bir şey eksikse neyin eksik olduğunu ve ne yapmanız gerektiğini söyleyip durur. Yeniden çalıştırmak güvenlidir.

Program "bu bilgisayar sertifikaya henüz güvenmiyor" derse bir kez şunu çalıştırın (onay ister):
`dotnet dev-certs https --trust`

**2. Başlatın:**

```
dotnet run deployment/standalone/start.cs
```

İlk başlatmada program yönetici hesabını (`admin`) hazırlar, şifresini bir kez ekrana yazar, `local` adlı worker
havuzunu ve bu bilgisayarın worker'ı için bir anahtar oluşturur. Sonra yazdığı adresi (örneğin `https://localhost:8443`)
tarayıcıda açın ve `admin` ile girin. Pencereyi kapatmak ya da Ctrl+C her şeyi durdurur. Pencere beklenmedik biçimde
kapandıysa: `dotnet run deployment/standalone/start.cs -- --stop`

**3. Sunucunuzu ve modelinizi tanıtın** (panoda, `admin` olarak):

1. **Yönetim → Altyapı → Ağ kuralları:** worker yalnızca burada izin verilen adreslere bağlanır. Test edeceğiniz MCP sunucusu
   için bir kural ekleyin (amaç: MCP sunucusu, adres ve port).
2. Proje oluşturun.
3. **Yönetim → Yapay zekâ modelleri:** sayfanın başındaki formu doldurun: servisin adresi, modelin adı, servis
   istiyorsa token'ı ve modelin ekleneceği proje. Token şifrelenerek saklanır, sonradan okunamaz ve yalnızca o adrese
   gönderilir. Pano yapay zekâ servisinin ağ kuralını da kendisi ekler.
4. **Sunucular**'dan MCP sunucunuzu bağlayın. Devamı [Kullanım Rehberi](KULLANIM.md)'ndedir.

Bu yolun tamamı, her adımda ne görmeniz gerektiğiyle birlikte: **[Tek bilgisayara kurulum ve ilk test: adım
adım](TEK-BILGISAYAR.md)**.

**Sunucu aynı bilgisayardaysa** (`localhost`, `127.0.0.1`): worker kendi bilgisayarına bağlanmayı varsayılan olarak
reddeder (platformun kendisi de oradadır). Ağ kuralını adres yerine **adres aralığı** olarak yazın: `127.0.0.1/32` ve
sunucunun portu; adres `http://` ile başlıyorsa "şifresiz http'ye izin ver" kutusunu işaretleyin.

**Yeni sürüme geçmek:** durdurun, `git pull`, sonra 1. ve 2. adımı yeniden çalıştırın. Veritabanındaki hiçbir şey
silinmez.

**Paket indiremeyen bilgisayarlar için hazır paket:** şirket ağı nuget.org'a ya da npm'e izin vermiyorsa (ya da
şirketin paket deposu güncel değilse) o bilgisayarda derleme yapılamaz. O zaman paketi derleme yapabilen bir
bilgisayarda hazırlayın: `deployment/standalone/package.sh`, içinde pano, Api, worker ve komut satırı aracı derlenmiş
olarak `artifacts/mcp-sentinel-standalone.zip` dosyasını üretir. Öteki bilgisayarda yalnızca .NET 10, SQL Server ve
RabbitMQ gerekir; ZIP'i açıp `setup.cmd` ve `start.cmd` çalıştırılır (seçenekler yukarıdakilerle aynıdır; Node.js
gerekmez). Paylaşımlı bir RabbitMQ için kullanıcıyı şifresiz yazın, `--rabbitmq amqp://kullanıcı@adres:5672/sanal-alan`:
şifre sorulur ve ekranda görünmez. Paketten kurulumda şifreler ve sertifikalar paket klasöründe değil, kullanıcı
klasöründe durur (Windows'ta `%LOCALAPPDATA%\mcp-sentinel\standalone`): paket klasörünü yenisiyle değiştirmek
ayarları silmez. Adım adım anlatım: [TEK-BILGISAYAR.md](TEK-BILGISAYAR.md).

**Bilmeniz gerekenler:**

- `deployment/standalone/.local/` klasörü şifreleri ve iki sertifikayı tutar; depoya girmez. İçindeki `keyring.pfx`
  kaybolursa saklanan gizli değerler (token'lar) okunamaz.
- Api, `--sql` ile verdiğiniz hesapla çalışır. Kalıcı kurulumda Api'nin yalnızca veri okuyup yazabilen ayrı bir
  hesabı olur (5. bölüm); bu yolda o ayrım yoktur.
- Kullanılan HTTPS sertifikası .NET'in geliştirme sertifikasıdır; yalnızca bu bilgisayarda geçerlidir. Panoya başka
  bilgisayarlardan erişilecekse 5. bölümdeki kurulum gerekir.

## 3. Giriş yöntemini seçin

MCP TestLab'a üç şekilde giriş yapılabilir. Hangisinin açık olduğunu ayarlar belirler; giriş sayfası buna göre şirket
hesabı düğmesini, kullanıcı adı/şifre formunu ya da ikisini birden gösterir.

### 3a. Dahili hesaplar (şirkette giriş sistemi yoksa)

Ürün kendi kullanıcılarını tutar. Ayarlar (ortam değişkeni olarak):

```
Sentinel__Authentication__LocalAccounts__Enabled=true
Sentinel__Authentication__Authority=                       # boş: şirket giriş sistemi yok
Sentinel__Bootstrap__LocalAdminUserName=admin
Sentinel__Bootstrap__LocalAdminPassword=<güçlü, geçici bir şifre>
```

- **İlk yönetici:** sistemde henüz hiç platform yöneticisi yokken `admin` ve bu şifreyle giriş yapan kişi platform
  yöneticisi olur ve hemen kendi şifresini belirlemek zorundadır. Bundan sonra bu iki ayarın bir etkisi kalmaz; kaldırın.
- **Kullanıcı eklemek:** Yönetim → Kişiler → Kullanıcılar → **Yeni kullanıcı**. Sistem 20 karakterlik geçici bir şifre üretir ve
  yalnızca bir kez gösterir; kişiye güvenli bir yoldan iletin. Kişi ilk girişte kendi şifresini belirler.
- **Şifre unutulursa:** Yönetim → Kişiler → Kullanıcılar → **Şifreyi sıfırla**. Yeni geçici şifre üretilir; kişinin açık
  oturumları kapanır.
- **Şifre kuralları:** en az 12 karakter, kullanıcı adını içermez, aynı birkaç karakterin tekrarı olamaz. Belirli
  aralıklarla şifre değiştirme zorunluluğu yoktur (güncel NIST önerisi).
- **Tahmin saldırısına karşı:** art arda 5 yanlış şifrede hesap 15 dakika kilitlenir; aynı bilgisayardan dakikada en
  fazla 10 deneme yapılabilir. Yanlış kullanıcı adı, yanlış şifre ve kilitli hesap dışarıdan aynı görünür; gerçek
  neden denetim kaydına yazılır.
- **Şifreler nasıl saklanır:** şifrenin kendisi değil, yavaş ve tuzlu bir özeti (PBKDF2-SHA512, 210.000 tur) saklanır.
- **CLI ve VS Code:** kişi sağ üstteki adına tıklayıp **Hesabım** sayfasından kişisel token oluşturur.

Ayar ayrıntıları: `Sentinel__Authentication__LocalAccounts__MaxFailedAttempts` (5), `LockoutMinutes` (15),
`MinPasswordLength` (12); `Sentinel__RateLimits__SignInPerMinute` (10).

### 3b. Şirketin giriş sistemi (OIDC)

Şirkette Microsoft Entra ID, Okta, Google Workspace, Keycloak, Authentik gibi bir sistem varsa kullanıcılar şirket
hesaplarıyla girer; şifreler o sistemde kalır. Giriş sisteminde iki "uygulama" (istemci) tanımlayın:

1. **Pano istemcisi** (örneğin `sentinel-dashboard`): gizli anahtarlı (confidential) web uygulaması, "authorization
   code" akışı ve PKCE. Geri dönüş adresi: `https://<sentinel-adresi>/signin-oidc`.
2. **Worker istemcisi** (örneğin `sentinel-worker`): "client credentials" akışı ve `sentinel-worker` rolü. (İsterseniz
   bunun yerine worker anahtarı kullanın — bkz. bölüm 4.)

Api ayarları:

```
Sentinel__Authentication__Authority=https://login.microsoftonline.com/<tenant-id>/v2.0   # giriş sisteminin adresi
Sentinel__Authentication__ClientId=sentinel-dashboard
Sentinel__Authentication__ClientSecret=<pano istemcisinin gizli anahtarı>
Sentinel__Authentication__Audience=sentinel-api
Sentinel__Bootstrap__PlatformAdminSubject=<ilk yöneticinin giriş sistemindeki kimliği>
```

Giriş sistemine göre farklar:
- **Entra ID:** kişinin kalıcı kimliği `oid` alanındadır: `Sentinel__Authentication__SubjectClaim=oid`. İstemci adı
  `azp` ya da `appid` alanındadır (`ClientIdClaim`).
- **Gruplar:** giriş sistemindeki grupları MCP TestLab ekiplerine bağlamak için `Sentinel__Authentication__GroupsClaim=groups`.
- **Keycloak:** rol ve grupların düz liste olarak gelmesi için "mapper" tanımlanmalıdır (geliştirme ortamındaki
  `deployment/compose/keycloak/sentinel-realm.template.json` örnektir).

### 3c. İkisi birlikte

İki ayar grubunu birlikte verirseniz giriş sayfası iki yolu da gösterir. Örneğin şirket çalışanları şirket hesabıyla,
dış danışmanlar dahili hesapla girer; ya da giriş sistemi çalışmadığında kullanılacak bir "acil durum" yönetici hesabı
tutulur.

## 4. Worker'lar

Testleri worker'lar çalıştırır. Her worker bir **havuza** aittir; havuz, worker'ın hangi ağdan hangi sunuculara
erişebildiğini temsil eder.

1. **Havuz oluşturun:** Yönetim → Altyapı → Worker'lar → Havuz oluştur (örneğin `general`).
2. **Worker'ın kimliği** — iki yoldan biri:
   - **Worker anahtarı** (giriş sistemi gerekmez): Yönetim → Altyapı → Worker'lar → **Worker anahtarları** → anahtar oluşturun ve
     hangi havuza hizmet edeceğini seçin. Anahtar bir kez gösterilir. Worker'ı şu ayarla başlatın:
     `Sentinel__Worker__WorkerKey=sntw_…`. Anahtarı iptal edince onu kullanan tüm worker'lar durur.
   - **Giriş sisteminden client credentials:** `Sentinel__Worker__Authority`, `ClientId`, `ClientSecret`; Api tarafında
     `Sentinel__Workers__Clients__0__ClientId` ve izin verilen havuzlar.
3. **Diğer worker ayarları:**
   ```
   Sentinel__Worker__ApiUrl=https://<sentinel-adresi>
   Sentinel__Worker__Pool=general
   Sentinel__Worker__RabbitMqUri=amqps://<kullanıcı>:<şifre>@<rabbitmq>:5671/
   Sentinel__Worker__PlatformNetworks__0=10.20.0.0/16      # platformun kendi ağları: asla test hedefi olamaz
   ```
4. **Ağ kuralları:** Yönetim → Altyapı → Ağ kuralları. Worker yalnızca burada izin verilen adres ve portlara bağlanır. Test
   edilecek her MCP sunucusu (ve kullanılacaksa model sağlayıcı) için bir kural ekleyin.

Worker'ın Api'ye, RabbitMQ'ya ve test edilecek sunuculara ağ erişimi olmalıdır; Api'nin worker'a erişmesi gerekmez.

## 5. Gerçek (üretim) kurulum

Ayrıntılar [DEPLOYMENT.md](../DEPLOYMENT.md)'dedir. Özet sıra:

1. **Veritabanı:** DBA, SQL Server'da veritabanını ve kullanıcıları oluşturur (`deployment/sql/` betikleri:
   `00-database.sql`, `10-roles.sql`). Api'nin kullanıcısı yalnızca veri okuma/yazma iznine sahiptir; şemayı migrator
   kurar.
2. **Gizli değerler:** veritabanı bağlantısı, RabbitMQ adresi, TLS sertifikası ve **Data Protection sertifikası**
   (`Sentinel__DataProtection__CertificatePath`, `CertificatePassword`). Bu sertifika kaybolursa saklanan gizli değerler
   okunamaz: şirketin sertifika kasasında yedekleyin.
3. **Kubernetes/OpenShift:** `deployment/helm/mcp-sentinel` chart'ı. Gizli değerler önceden Kubernetes Secret olarak
   oluşturulur, chart onları adıyla kullanır. Giriş sistemi varsa örnek dosya `ci/production-values.yaml`, yoksa
   `ci/local-accounts-values.yaml`'dır. Giriş sistemi olmadan kurulum (ayrıntısı aşağıda, 5.1).
4. **Docker sunucuları (Kubernetes yoksa):** `deployment/compose/compose.yaml` örnek alınabilir; ama o dosya
   geliştirme içindir (geliştirme sertifikaları, deneme Keycloak'ı, SQL Server Developer Edition).
5. **Ters vekil sunucu (reverse proxy) arkasında:** proxy TLS'i sonlandırıyorsa adresini
   `Sentinel__ReverseProxy__TrustedProxies__0` ayarına yazın; yoksa pano değişiklikleri çalışmaz.
6. **İzleme:** `/health/ready` adresi hazır olup olmadığını söyler; log, metrik ve izler OpenTelemetry ile
   (`OTEL_EXPORTER_OTLP_ENDPOINT`) şirketin izleme sistemine gönderilir.
7. **Yedekleme:** SQL Server yedeği yeterlidir (RabbitMQ'da kalıcı veri yoktur); Data Protection sertifikasını ayrıca
   saklayın. Geri yükleme provası için `docs/runbooks/restore.md`.

### 5.1 Kubernetes'e giriş sistemi olmadan kurulum (Helm)

1. Değer dosyanızı `deployment/helm/mcp-sentinel/ci/local-accounts-values.yaml`'dan başlatın. Orada
   `api.authentication.authority` boştur ve `api.localAccounts.enabled: true`'dur. İlk yönetici
   `bootstrapAdminUserName: admin` ile adlandırılır.
2. Gizli değerleri Secret olarak oluşturun. İlk yöneticinin başlangıç şifresi `mcp-sentinel-api` Secret'ında
   `local-admin-password` anahtarına yazılır. Örnek:
   `kubectl create secret generic mcp-sentinel-api --from-literal=local-admin-password='…' …`
   (diğer anahtarlar chart README'sindeki tabloda).
3. Kurun: `helm upgrade --install sentinel deployment/helm/mcp-sentinel -n sentinel -f benim-degerlerim.yaml`.
   Bu adımda veritabanı şeması kurulur, sonra Api hazır olur.
4. Panoya `admin` ve başlangıç şifresiyle girin. Sistem hemen yeni bir şifre ister. Bu ilk yönetici ayarı yalnızca hiç
   yönetici yokken çalışır; sonradan kimse onunla içeri giremez.
5. **Yönetim → Altyapı → Worker'lar → Havuz oluştur** ile havuzu (ör. `general`) oluşturun. Ardından aynı sayfadaki **Worker
   anahtarları** bölümünde o havuz için bir anahtar üretin (**Worker anahtarı oluştur**). Anahtar yalnızca bir kez gösterilir.
6. Anahtarı worker Secret'ına koyun:
   `kubectl -n sentinel patch secret mcp-sentinel-worker -p '{"stringData":{"worker-key":"sntw_…"}}'`.
   Anahtar gelene kadar worker pod'u `CreateContainerConfigError` durumunda bekler. Bu bir hata değildir: anahtar
   gelince kendiliğinden başlar.
7. Worker birkaç saniye içinde **Yönetim → Altyapı → Worker'lar** listesinde "active" olarak görünür. Diğer kişileri
   **Yönetim → Kişiler → Kullanıcılar → Yeni kullanıcı** ile ekleyin.

Bir anahtar iptal edilirse onu kullanan worker bir sonraki isteğinde reddedilir. Anahtarı değiştirmek için: yeni
anahtar üretin, Secret'ı güncelleyin ve `kubectl -n sentinel rollout restart deployment/sentinel-worker-general`
komutunu çalıştırın.

## 6. Kurulum sonrası kontrol listesi

- [ ] İlk yönetici kendi şifresini belirledi; `LocalAdminPassword` ayarı kaldırıldı.
- [ ] Tüm bağlantılar HTTPS; sertifikalar şirketin sertifika otoritesinden.
- [ ] Worker'ların `PlatformNetworks` ayarı platformun ağlarını içeriyor.
- [ ] Ağ kuralları yalnızca test edilecek sunucuları içeriyor.
- [ ] Veritabanı ve Data Protection sertifikası yedekleniyor; bir geri yükleme denendi.
- [ ] Denetim kaydında "Zinciri doğrula" başarılı.
- [ ] İmajlar şirketin tarayıcısından geçirildi ve imzalandı (ürünle birlikte yapılmadı).
- [ ] Canlıya almadan önce şirketin güvenlik ekibi sızma testi yaptı.
