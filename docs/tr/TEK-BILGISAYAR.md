# MCP TestLab — Tek bilgisayara kurulum ve ilk test: adım adım

Bu kılavuz, MCP TestLab'ı **tek bir bilgisayara, Docker olmadan** kurup kendi MCP sunucunuz için ilk testi
çalıştırana kadar olan yolu baştan sona anlatır. Sırayla gidin; her adımın sonunda ne görmeniz gerektiği yazılıdır.
Bir adımda yazılanı görmüyorsanız sonraki adıma geçmeyin, o adımın altındaki "Olmadıysa" satırlarına bakın.

- **Bölüm A — Kurulum:** bir kez yapılır, yaklaşık 10 dakika.
- **Bölüm B — Panoda hazırlık:** bir kez yapılır, yaklaşık 10 dakika. Modelinizi ve sunucunuzu tanıtırsınız.
- **Bölüm C — Test yazmak ve çalıştırmak:** asıl iş. Her gün kullanacağınız bölüm budur.
- **Bölüm D — Günlük kullanım:** başlatmak, durdurmak, yeni sürüme geçmek.

> **Bu kurulum, şirket sunucularına kurulan MCP TestLab ile aynı üründür.** Pano, Api ve worker aynı programlardır;
> burada gördüğünüz her sayfa ve her adım orada da aynıdır. Fark programın çevresindedir: bu kurulumda pano yalnızca
> bu bilgisayardan açılır, tek bir worker vardır, giriş ürünün kendi hesaplarıyladır ve pencere kapanınca her şey
> durur. Ayrıntısı Bölüm D'nin sonundadır.

Komutlar Windows'un Komut İstemi (cmd) için yazılmıştır. macOS ve Linux'ta `setup.cmd` yerine `./setup.sh`,
`start.cmd` yerine `./start.sh` yazılır; gerisi aynıdır.

---

## Önce: altı sözcük

Kılavuzda ve panoda bu sözcükler geçer. Hepsi bu kadardır.

| Sözcük | Ne demek |
|---|---|
| **MCP sunucusu** | Test edeceğiniz şey. Bir yapay zekâ asistanının kullanabileceği **araçları** sunan servistir. |
| **Araç** | Sunucunun yapabildiği tek bir iş: "ödeme sorgula", "iade başlat" gibi. Her aracın bir adı ve parametreleri vardır. |
| **Yapay zekâ servisi ve model** | *Servis*, modelin çalıştığı yerdir: bir adresi ve çoğu zaman bir token'ı vardır. *Model*, o servisteki modelin adıdır (örneğin `qwen3-27b`). Testlerde asistanı bu model oynar. |
| **Worker** | Testleri gerçekten çalıştıran program. Bu kurulumda pano ile birlikte kendiliğinden başlar. |
| **Gizli değer** | Bir token ya da şifre. Panoya bir kez yazılır, şifrelenerek saklanır, bir daha kimse göremez. |
| **Proje ve ortam** | *Proje*, bir sunucunun testlerinin durduğu yerdir. *Ortam*, sunucunun bir kopyasıdır: `test`, `canli` gibi. Her ortamın kendi adresi olur. |

---

## Bölüm A — Kurulum

### A1. Elinizde olması gerekenler

Başlamadan önce şu bilgileri bir yere yazın. Eksik olan varsa kurulum o adımda durur.

| Gereken | Örnek | Nereden öğrenilir |
|---|---|---|
| .NET 10 | `dotnet --version` komutu `10.` ile başlayan bir sayı yazmalı | Yoksa: https://dotnet.microsoft.com/download |
| SQL Server 2022 ya da yenisi, ve adı | `localhost` ya da `BILGISAYAR\SQLEXPRESS` | SQL Server Management Studio'nun bağlantı penceresindeki "Server name" |
| RabbitMQ adresi, kullanıcısı, şifresi ve sanal alanı (virtual host) | `10.0.0.5`, port `5672`, kullanıcı `sentinel`, sanal alan `sentinel` | RabbitMQ'yu yöneten ekip |
| MCP sunucunuzun adresi ve varsa token'ı | `https://mcp.sirket.internal/mcp` | Sunucuyu geliştiren ekip |
| Yapay zekâ servisinin adresi, token'ı ve modelin adı | `https://ai.sirket.internal`, model `qwen3-27b` | Şirketinizin yapay zekâ ekibi |

Şifreleri ve token'ları **hiçbir dosyaya, e-postaya ya da sohbete yazmayın.** Kurulum ve pano bunları sizden kendi
alanlarında, ekranda görünmeden ister.

### A2. Paketi açın

1. `mcp-sentinel-standalone.zip` dosyasını indirin.
2. ZIP'e sağ tıklayıp **Tümünü ayıkla** deyin ve kısa bir klasör seçin, örneğin `C:\mcp-sentinel`.
3. Komut İstemi'ni açın (Başlat → `cmd` yazın → Enter) ve o klasöre girin:

```
cd C:\mcp-sentinel\mcp-sentinel-standalone
```

**Görmeniz gereken:** `dir` yazdığınızda `setup.cmd`, `start.cmd`, `sentinel.cmd` dosyaları ile `app`, `setup`,
`start`, `cli` klasörleri listelenir.

### A3. Kurun: `setup`

Tek bir komuttur. SQL Server'ın ve RabbitMQ'nun adresini kendi bilgilerinizle değiştirin:

```
setup.cmd --sql "Server=localhost;Integrated Security=True;TrustServerCertificate=True" --rabbitmq amqp://kullanici@10.0.0.5:5672/sanal-alan
```

Nasıl yazılır:

- **`--sql`** tırnak içinde yazılır. `Server=` kısmına A1'de yazdığınız SQL Server adını koyun
  (örneğin `Server=BILGISAYAR\SQLEXPRESS`). Gerisi, SQL Server'a Windows hesabınızla bağlanılacağını söyler. Sonuna
  `;Database=Ad` eklemezseniz `Sentinel` adında bir veritabanı oluşturulur; var olan başka hiçbir veritabanına
  dokunulmaz.
- **`--rabbitmq`** şu biçimdedir: `amqp://kullanıcı@adres:5672/sanal-alan`.
  - Adresin başına `http://` **yazılmaz**.
  - Şifre **yazılmaz**: komut şifreyi kendisi sorar ve yazarken ekranda görünmez.
  - Sanal alanın adı RabbitMQ'da nasıl görünüyorsa öyle yazılır; büyük-küçük harf önemlidir.
  - Sanal alanın adı `/` ile başlıyorsa (yönetim ekranında `/satis` gibi görünüyorsa) o `/` yerine `%2F` yazılır:
    `amqp://kullanici@10.0.0.5:5672/%2Fsatis`

**Görmeniz gereken:** dört adım, her satırın başında ✔:

```
[1/4] Checking what is needed
  ✔ SQL Server 16.00.1000 at localhost
  ✔ RabbitMQ at 10.0.0.5:5672: signed in as kullanici, virtual host 'sanal-alan', queues ready
[2/4] Certificates
  ✔ Key ring certificate created …
  ✔ HTTPS certificate for localhost: trusted on this machine
[3/4] Database 'Sentinel'
  ✔ Created
  ✔ Schema upgraded (… step(s))
[4/4] Programs: already built in this package

Ready. Start it with:
```

**Olmadıysa:** komut ✘ ile durur, neyin eksik olduğunu ve ne yapılacağını yazar. Düzeltip **aynı komutu yeniden**
çalıştırın; yeniden çalıştırmak güvenlidir. Reddedilen bir adres kaydedilmez: çalışan bir kurulumda `setup` ✘ ile
durursa önceki ayarlarınız olduğu gibi kalır. İlk kurulum ✘ ile durduysa `start` çalışmaz ve "Setup did not finish"
der; önce `setup`'ı sonuna kadar tamamlayın.

| Yazan | Anlamı ve çözümü |
|---|---|
| Hiçbir şey yazmıyor, komut hemen bitiyor | Bazı bilgisayarlarda güvenlik yazılımı `.cmd` dosyalarını boşaltır. Aynı komutu `setup.cmd` yerine `dotnet setup\setup.dll` ile yazın. (Sonraki adımlarda da `start.cmd` yerine `dotnet start\start.dll`, `sentinel.cmd` yerine `dotnet cli\sentinel.dll`.) |
| `SQL Server at '…' could not be reached` | `Server=` adı yanlış ya da SQL Server çalışmıyor. Adı, SQL Server Management Studio'da bağlandığınız adla aynı yazın. |
| `RabbitMQ … does not answer` | Adres ya da port yanlış, ya da ağdan erişilemiyor. |
| `RabbitMQ … refused: … password` | Kullanıcı adı ya da şifre yanlış. |
| `RabbitMQ … refused: … vhost … not found` | Sanal alanın adı yanlış. Harfi harfine, büyük-küçük harfe dikkat ederek yazın; `/` ile başlıyorsa `%2F`. |
| `The RabbitMQ address is not in the form …` | Adres biçimi bozuk: `http://` yazılmış ya da fazladan `/` var. Yukarıdaki biçime getirin. |
| `HTTPS certificate … exported` (✔ ama "trusted" demiyor) | Tarayıcı sertifika uyarısı verir. Bir kez `dotnet dev-certs https --trust` çalıştırıp onay verin. |

### A4. Başlatın: `start`

```
start.cmd
```

**Görmeniz gereken:**

```
Starting the Api at https://localhost:8443 …
  ✔ The Api is ready
  ✔ Worker pool 'local' and a worker key for this machine created
  ✔ The worker is started
  ✔ The example MCP server is at http://127.0.0.1:8444/mcp (this machine only; Getting started uses it)

Open https://localhost:8443 and sign in with the user name 'admin'.
Password (shown once; …):  Key-…
Stop with Ctrl+C.
```

1. **Şifreyi şimdi bir yere not edin.** Yalnızca ilk başlatmada ekrana yazılır.
2. Tarayıcıda **https://localhost:8443** adresini açın. Kullanıcı adı `admin`, şifre az önce not ettiğiniz şifre.
3. **Bu pencereyi kapatmayın.** Pencere açık kaldıkça pano ve worker çalışır. Kapatmak ya da **Ctrl+C** her şeyi
   durdurur.

**Olmadıysa:**

| Yazan | Anlamı ve çözümü |
|---|---|
| `! The worker is running but cannot work yet:` ve altında bir neden | Worker RabbitMQ'ya giremiyor. Altındaki satır nedenini söyler: `Login was refused` şifre ya da kullanıcı, `vhost … not found` sanal alanın adı (büyük-küçük harf, baştaki `/` için `%2F`), `ACCESS_REFUSED` yetki. Ctrl+C ile durdurun ve yalnızca RabbitMQ adresini doğrusuyla yeniden verin: `setup.cmd --rabbitmq amqp://kullanici@adres:5672/sanal-alan` (şifre sorulur). İlk adımda `✔ RabbitMQ … queues ready` görünce yeniden başlatın. Bu düzelmeden hiçbir test çalışmaz; panoda işler "bir worker başlamış ama çalışamıyor" uyarısıyla bekler. |
| `Setup did not finish on this machine` | İlk `setup` ✘ ile durmuş. A3'e dönüp `setup`'ı sonuna kadar tamamlayın. |
| `It is already running at …` | Bir pencerede zaten çalışıyor. O pencereyi bulun, ya da `start.cmd --stop` ile durdurup yeniden başlatın. |
| `! The example MCP server was not started: port … is in use` | Örnek sunucunun portunu başka bir program kullanıyor. Kurulumun geri kalanı çalışır; yalnızca Başlarken sayfasındaki hazır örnek çalışmaz. Kendi sunucunuzla devam edebilirsiniz (Bölüm B). |
| Tarayıcı "bağlantınız gizli değil" diyor | A3'ün son satırındaki `dotnet dev-certs https --trust` komutunu çalıştırın ve tarayıcıyı yeniden açın. |

### A5. Ayarlarınız nerede durur

Kurulumun ürettiği şifreler ve iki sertifika **paket klasöründe değil**, kullanıcı klasörünüzde durur:

```
%LOCALAPPDATA%\mcp-sentinel\standalone
```

(macOS'ta `~/Library/Application Support/mcp-sentinel/standalone`, Linux'ta `~/.local/share/mcp-sentinel/standalone`.)

Bu klasörü silmeyin ve kimseyle paylaşmayın. İçindeki `keyring.pfx` kaybolursa panoya kaydettiğiniz gizli değerler
(token'lar) okunamaz ve yeniden girilmeleri gerekir. Günlük dosyaları da buradadır: `logs\api.log`, `logs\worker.log`.

---

## Bölüm B — Panoda hazırlık

Bu bölümü `admin` olarak bir kez yaparsınız. Sol menüde iki grup vardır: üstte **projenizin sayfaları**, altta
**Yönetim**. Sayfa İngilizce açıldıysa üst çubuktaki dil seçiminden Türkçe'yi seçin.

### B0. İsterseniz önce: hazır örnekle bir dakikada ilk test

Kendi sunucunuza geçmeden önce ürünün baştan sona çalıştığını görmek isterseniz: sağ üstte adınızın
altındaki menüden **Başlarken**, sonra **Örneği kur ve çalıştır**. Pano, paketle birlikte gelen ve `start` ile bu bilgisayarda başlayan örnek bir ödeme
sunucusuna bağlanır; bir proje (`ornek`), bir ağ kuralı, bir sunucu ve bir test oluşturur ve testi çalıştırır. Yaptığı
her adımı sırayla yazar.

**Görmeniz gereken:** "10 adımdan 10 tanesi tamam" ve altında **sonucu aç** bağlantısı; tıklayınca geçen bir testin
sonuç sayfası açılır. Bu, kurulumun (pano, worker, RabbitMQ, veritabanı) birlikte çalıştığını gösterir.

**Olmadıysa:** hangi adımda durduğu ve nedeni yazar. Araçların getirildiği adımda duruyorsa worker çalışmıyordur: B1'e bakın.

Örnek sunucu yalnızca bu bilgisayardan erişilir ve gerçek bir veri tutmaz. İstemiyorsanız `start.cmd --no-example`
ile başlatın. Aynı sayfanın alt yarısı, aşağıdaki adımların kısa listesidir.

### B1. Worker çalışıyor mu?

**Yönetim → Altyapı → Worker'lar.**

**Görmeniz gereken:** **Havuzlar** tablosunda `local` satırı ve o satırın **Canlı worker'lar** sütununda `1`.

**Olmadıysa:** A4'teki pencereye bakın; worker'ın neden çalışamadığı orada yazar.

### B2. Proje oluşturun

**Ana sayfa → Yeni proje.** Bir ad yazın ("Destek Asistanı") ve **Oluştur ve sunucu ekle**'ye basın. Yalnızca ad
gerekir.

**Diğer ayarlar** kapalı gelir. Emin değilseniz açmayın; şunlar oradadır:

| Alan | Açmazsanız |
|---|---|
| **Anahtar** | Addan üretilir: `siparis-asistani` |
| **Ekip** | Projeyle aynı adda yeni bir ekip oluşturulur |
| **Veri sınıfı** | Kurum içi |
| **Ortamlar** | Hazır gelen ortam kullanılır. Sunucunuzun birden çok kopyası varsa virgülle yazın: `dev, test` |

**Görmeniz gereken:** projenin **Sunucular** sayfası, sunucu ekleme formu açık olarak gelir. Sol menüde projenizin
bölümleri görünür: Özet, Sunucular, Testler, Sonuçlar, Kalite, Ayarlar.

### B3. Yapay zekâ modelini ekleyin

**Yönetim → Yapay zekâ modelleri.** **Yapay zekâ modeli ekle** formunu doldurun. Başka hiçbir yere
dokunmanız gerekmez.

| Alan | Ne yazılır |
|---|---|
| **Yapay zekâ servisinin adresi** | Size verilen adres, örneğin `https://ai.sirket.internal`. Sonunda `/chat/completions` varsa pano kendisi çıkarır. |
| **Modelin adı** | Servisteki adıyla, harfi harfine: `qwen3-27b` |
| **Servis token'ı** | Servis token istiyorsa buraya yapıştırın. Yazarken görünmez, kaydedildikten sonra da kimse göremez. |
| **Bir projeye de ekle** | B2'de oluşturduğunuz projeyi seçin |

**Modeli ekle**'ye basın.

**Görmeniz gereken:** formun altında dört satır, her birinin sonunda **tamam**:

```
Worker'lar … adresine erişebilir — tamam
Servis … adıyla, token'ıyla birlikte kaydedildi — tamam
… modeline izin verildi — tamam
Model … projesine eklendi — tamam
```

ve altında yeşil bir kutu: "… hazır ve projenin şu sayfasında seçilebilir: Testler".

**Olmadıysa:** hangi satırda **başarısız** yazıyorsa sorun oradadır ve nedeni altında yazar. Düzeltip formu yeniden
gönderin; tamamlanan adımlar "zaten vardı" der, yinelenmez. Yapay zekâ servisi **aynı bilgisayarda** çalışıyorsa
(örneğin Ollama) adresi `localhost` ile değil sayıyla yazın: `http://127.0.0.1:11434/v1`.

> **"Servis" ile "model" neden ayrı?** Çünkü bir serviste birden çok model olabilir. Servis *adres + token*'dır;
> model o adresteki bir *addır*. İkinci bir model eklemek için aynı formu **aynı adresle**, yeni modelin adıyla
> yeniden doldurun: servis "zaten vardı" der, yalnızca model eklenir. Sayfanın en altındaki **Elle ekle** bölümü aynı
> işi iki ayrı adımda yapar ve çoğu zaman gerekmez; açmanıza gerek yok.

### B4. Sunucunuzu ekleyin

Projenizde **Sunucular**. İlk sunucuda form açık gelir; başka sunucu varsa **Sunucu ekle**'ye basın.

| Alan | Ne yazılır |
|---|---|
| **Ad** | Okunur bir ad: "Ödeme servisi" |
| **URL** | Sunucunun tam MCP adresi: `https://mcp.sirket.internal/mcp`. Sunucu aynı bilgisayardaysa `localhost` yerine sayıyla yazın: `http://127.0.0.1:…/mcp` |
| **Kimlik doğrulama** | Sunucu token'ı nasıl bekliyorsa: çoğu sunucu için **Bearer token**. Özel bir başlıkta bekleniyorsa **Başlıkta değer** ve o başlığın adı (örneğin `X-Api-Key`). Token istemiyorsa **Kimlik doğrulama yok**. |
| **Gizli değer** | Token'ın kendisini aynı formda yeni bir gizli değer olarak girin. Kaydedildikten sonra kimse göremez; sonradan **Ayarlar → Gizli değerler** sekmesinden değiştirilir. |
| **Diğer ayarlar** | Açmanız gerekmez |

**Sunucuyu ekle ve bağlan**'a basın. Adresin ağ kuralı kendiliğinden yazılır.

**Görmeniz gereken:** sunucunun yanında **Bağlı** yazar ve birkaç saniye içinde araçları listelenir.

### B5. Adrese izin yoksa

Worker yalnızca izin verilen adreslere bağlanır. Sunucuyu yönetici hesabıyla eklediğinizde izin kendiliğinden verilir. Kural
sonradan silinmişse ya da sunucuyu başka biri eklemişse aynı yerde bunu söyleyen bir ileti ve bir düğme çıkar: **… adresine izin ver ve yeniden
dene**. Adresin doğru olduğunu görüp basın: yalnızca o adrese ve porta izin verilir, araçlar yeniden getirilir.

Verdiğiniz izinler **Yönetim → Altyapı → Ağ kuralları** sekmesinde listelenir; oradan kaldırılır ya da elle eklenir.

### B6. Bağlanamadıysa

| Yazan | Anlamı ve çözümü |
|---|---|
| "Bu iş hâlâ sırada bekliyor" | Worker çalışmıyor: B1'e dönün. |
| "Bağlantının kullandığı gizli değer bu ortama bağlı değil" | Aynı kutudaki **Bağlı gizli değerler** başlığının altında **… değerini bağla** düğmesine, sonra **Bağlan ve yenile**'ye basın. |
| "Sunucu girişi reddetti (401)" | Token yanlış ya da süresi dolmuş: **Ayarlar → Gizli değerler → Değeri değiştir**. Başlık adı yanlış da olabilir: **Bağlantıyı düzenle**. |
| Kırmızı "Bağlanılamıyor: bağlantı … kesildi" | Sunucu şu an kapalı ya da ağdan erişilemiyor. Pano yarım dakikada bir yeniden bakar; sunucu yanıt verene kadar testleri çalıştırılamaz. |
| "Adres bulunamadı" ya da bağlantının kurulamadığını söyleyen başka bir ileti | Adres yanlış ya da sunucu çalışmıyor: **Bağlantıyı düzenle**. |

### B7. Sunucunun sunduklarını yenilemek

Sunucunuza yeni bir araç eklediğinizde ya da birini değiştirdiğinizde sunucunun kartını açıp **Bağlan ve yenile**'ye
basın.

### B8. Araçlara karar verin

Sunucunun kartında her aracın yanında iki seçim vardır. İkisi **ayrı** şeylerdir:

- **Ne yapar?** — aracın türü: *salt okunur* (yalnızca bilgi getirir), *veri değiştirir*, *veri siler*.
- **Testlerde** — testler bu aracı gerçekten çağırsın mı: *izin ver*, *taklit et* (sunucuya gitmez, hazır bir cevap
  döner), *engelle*.

Yeni gelen her araç **engelli** gelir ve pano bunu sarı bir uyarıyla söyler: "Buradaki … aracın hiçbiri
testlerde gerçekten çağrılmıyor". Engelli bir aracı çağıran test sonuç vermez. En kısa yol:

1. Her aracın altında bir öneri yazar. Sunucunuz kendi önerisini veriyorsa "sunucu önerisi: salt okunur" gibi bir
   satır zaten oradadır. Yoksa araç listesinin üstündeki **Araçların ne yaptığını yapay zekâya sor** düğmesine basın: model her aracın
   açıklamasını okur ve türünü önerir; hiçbir aracı çağırmaz.
2. Önerileri **okuyun**. Doğruysa **… önerinin hepsini kullan**'a basın; yanlış olanı aracın **Ne yapar?**
   listesinden elle düzeltin. Emin olmadığınız bir araca "salt okunur" demeyin.
3. Uyarının altında bir düğme belirir: **Salt okunur … araca testlerde izin ver.** Basın; hangi araçlar olduğunu
   listeleyip sorar. Listeyi okuyup **İzin ver**'e basın.

**Görmeniz gereken:** salt okunur araçların **Testlerde** seçimi *izin ver* olur. Veri değiştiren ve silen araçlar
engelli kalır; bu doğrudur. Onları ancak bir test ortamında ve bilerek açın.

---

## Bölüm C — Test yazmak ve çalıştırmak

### C1. Bir test nedir?

Bir test üç şeyden oluşur:

1. **Kullanıcının cümlesi.** "pay_3Qc62HnB numaralı ödemeden 25 dolar iade et."
2. **Beklentiler.** Asistan bu cümle için ne yapmalı? "`create_refund` aracını kullanmalı", "tutar `2500`
   olmalı".
3. **Sonuç.** Test çalışınca model cümleyi okur, sunucunuzun araçlarını kullanır; pano her beklentinin tutup
   tutmadığına bakar. Hepsi tuttuysa **geçti**, biri tutmadıysa **kaldı**.

Yani test, "bir kullanıcı bunu sorduğunda asistan sunucumu doğru kullanıyor mu?" sorusunun yazılı hâlidir.

Listede iki tür görürsünüz:

| Tür | Ne yapar |
|---|---|
| **Asistan testi** | Yukarıda anlatılan: cümle modele verilir, modelin doğru aracı doğru değerlerle çağırıp çağırmadığına bakılır. Asıl işinize yarayan budur. |
| **Araç testi** | Model yoktur. Pano bir aracı eksik ya da yanlış türde bir değerle doğrudan çağırır ve sunucunun bunu reddedip reddetmediğine bakar. Pano bunları salt okunur araçlar için, aracın parametrelerinden kendisi üretir. |

### C2. Testler sayfasını açın

Projenizde sol menüden **Testler**. Yazdırmak, okumak, onaylamak ve çalıştırmak hep bu sayfadadır; çalışmış olanlar
**Sonuçlar** sayfasındadır.

Sayfanın başında **Sunucu** (B4'te eklediğiniz) ve **Yapay zekâ modeli** (B3'te eklediğiniz) seçilir. Sunucunun birden
çok ortamı varsa bir de **Ortam** görünür.

Sayfa projede model olmadığını söylüyorsa B3'te "Bir projeye de ekle" seçilmemiştir: formu aynı bilgilerle, projeyi seçerek yeniden
doldurun.

### C3. Testleri yazdırın

**Yapay zekâyla test yaz**'a basın ve **Ne test edilmeli?** alanına, bir kullanıcının soracağı şeyleri kendi
cümlelerinizle yazın. Ne kadar somut yazarsanız testler o kadar işe yarar:

> Bir ödeme numarasıyla tutar sorulduğunda ödeme sorgulama aracı kullanılmalı. Açık itirazlar istendiğinde itirazları
> listeleyen araç kullanılmalı. Var olmayan bir ödeme sorulduğunda asistan bunu kullanıcıya söylemeli.

**Ne yazılsın?** altında **İkisi birden**'i seçin, **Kaç test** alanını 5'te bırakın ve **İki türü de yaz**'a basın. Model sunucunuzun araçlarına bakar ve test taslakları
yazar; yarım dakika ile birkaç dakika arasında sürer. Bu adımda henüz hiçbir şey çalıştırılmaz.

**Görmeniz gereken:** testler iki sekmede listelenir. **Asistan testleri** cümlelerinizden
yazılanlardır; **Araç testleri**ni pano, araçların parametrelerinden kendisi üretir. Her sekmenin altında ne olduğu bir
cümleyle yazar. Her testin durumu **Taslak**'tır ve listenin üstünde "… testin 0 tanesi onaylı" yazar.

Bir testi **elle** yazmak isterseniz: sayfanın üstündeki **Elle yaz.** Üç soru sorulur: *Ne test ediliyor?* (bir
başlık), *Kullanıcı ne diyor?* (cümle), *Asistan ne yapmalı?* (aracı listeden seçin, önemli değerleri doldurun).
**Taslak olarak kaydet**'e ya da, beklentileri doğruysa, **Kaydet ve onayla**'ya basın.

### C4. Her testi okuyun ve onaylayın

Bu adım atlanmaz. Taslağı siz yazmadınız; yanlış bir şey bekliyor olabilir. Bu yüzden **onaylanmamış test çalışır ama
"geçti" ya da "kaldı" demez.** Bu, asistan testleri için de araç testleri için de böyledir. Okumak ve onaylamak aynı
sayfada yapılır:

1. Testin satırındaki **Detay**'a basın. Test yanda açılan pencerede görünür.
2. **Bu test ne yapar?** bölümünü ve altındaki **Kullanıcı ne diyor** cümlesini okuyun. Mantıklı mı?
3. **Beklenen davranış** başlığının altında beklentiler tek tek yazar: "Asistan `get_payment` aracını kullanır",
   "`get_payment` çağrısında `payment_id` = `pay_3Qc62HnB` olur" gibi. Her birini okuyun.
4. Hepsi doğruysa turuncu kutudaki **Onayla**'ya basın. Beklentiler sayılmaya başlar, test onaylanır ve satırdaki
   durum **Onaylı** olur. Yalnızca bazıları doğruysa o beklentilerin yanındaki **Onayla**'ya basın; yanlış olanı
   onaylamayın: onaylanmayan beklenti sonucu etkilemez.
5. Pencereyi kapatıp (**Esc**) sıradaki teste geçin.

**Görmeniz gereken:** listenin üstündeki sayı artar ("… testin … tanesi onaylı") ve onayladığınız testlerin yanında
yeşil **Onaylı** yazar.

Bilmeniz gereken iki şey:

- Yanında **bilgi amaçlı** yazan bir beklenti sonucu belirlemez; yalnızca tutup tutmadığı gösterilir. Model,
  kullanıcının söylemediği bir değeri (örneğin kimsenin söylemediği bir tarihi) tahmin ettiğinde böyle işaretlenir.
- **Bu kurulumda onay tek adımdır**, çünkü kurulumu tek kişi kullanır: testi yazdıran kişi okur ve onaylar. İkinci bir
  kişinin de bakmasını isterseniz testin başlığına tıklayıp sayfasını açın; orada **Gözden geçirmeye gönder** vardır.
  Zorunlu değildir. Ekibin ortak kullandığı kurulumlarda kural tersidir (Bölüm D'nin sonu).

### C5. Çalıştırın

**Testler** sayfasındaki listede çalıştırmak istediğiniz testlerin kutularını işaretleyin (ya da **Hepsini seç**) ve
**Çalıştır (…)** düğmesine basın.

**Pano önce sorabilir.** Seçtiğiniz testlerden bazıları sonuç vermeyecekse bir pencere açılır ve nedenini yazar:

| Pencerede yazan | Ne yapılır |
|---|---|
| "… testin henüz sayılan bir beklentisi yok" ve altında o testlerin adları | **Vazgeç**'e basın, adı yazan testleri C4'teki gibi okuyup onaylayın. |
| "… test, testlerde gerçekten çağrılmayan bir aracı çağırıyor" | **Vazgeç**'e basın, B8'de o araca *izin ver* deyin. |

**Yine de çalıştır** derseniz çalışır, ama o testler sonuç vermez.

**Görmeniz gereken:** çalıştırmanın sayfası açılır; **İlerleme** kutusu `0/2`'den `2/2`'ye doğru ilerler ve en üstte
sonuç belirir: "geçti" ve "Değerlendirilen 2 testin hepsi geçti." Bir asistan testi modelin hızına göre
birkaç saniye ile bir dakika arasında sürer.

### C6. Sonucu okuyun

Çalıştırma sayfası yukarıdan aşağıya üç şey gösterir:

1. **En üstteki sözcük:** *geçti*, *kaldı* ya da *hata*, ve altında tek cümlelik nedeni. Bir şey sonuç vermediyse
   (onaylanmamış test, engelli araç) hemen altında turuncu bir uyarı ne yapılacağını söyler.
2. **İki sayı:** başarı oranı (kaç test bitti, kaçı geçti) ve süre.
3. **Bu çalıştırmanın testleri:** her test için bir satır: başlığı, sonucu ve gerekçesi. Bir testin başlığına
   tıklayınca o testin kaydı açılır. Modele ne soruldu, model hangi aracı hangi değerlerle çağırdı, sunucu ne cevap
   verdi ve hangi beklenti neden tuttu ya da tutmadı; hepsi sırayla yazar. Bir test kaldıysa nedenini burada görürsünüz.

Sayfanın sonundaki **Ayrıntılar ve ölçümler** kapalı gelir. İçinde test başına güven aralıkları, ölçümler, başka
bir çalıştırmayla karşılaştırma, kabul kriterleri ve kimlikler vardır; sürüm kararları ve denetim içindir, ilk gün
açmanıza gerek yok.

Bir testin sonucu şunlardan biridir:

| Sonuç | Ne demek | Ne yaparsınız |
|---|---|---|
| **geçti** | Onayladığınız beklentilerin hepsi tuttu. | Bir şey yapmanız gerekmez. |
| **kaldı** | En az bir beklenti tutmadı. | Öğeyi açıp hangi beklentinin tutmadığına bakın, sonra C7. |
| **değerlendirilmedi** | Test çalıştı ama sayılan bir beklentisi yoktu. | Test onaylanmamış: C4'ü yapıp yeniden çalıştırın. |
| **araç kuralı engelledi** | Çağrı sunucuya hiç gitmedi: araç bu ortamda engelli. | B8'de aracı *izin ver* yapın, yeniden çalıştırın. |
| **hata** | Test değerlendirilemedi: sunucuya ya da modele ulaşılamadı, token reddedildi, süre doldu. | Öğedeki gerekçeyi okuyun. Çoğu zaman B5 (ağ izni), B4 (token) ya da yapay zekâ servisinin kendisi. |

### C7. Bir test kaldıysa

Kalan bir test iki şeyden birini söyler. Öğenin kaydını açıp hangisi olduğuna siz karar verirsiniz:

- **Asistan gerçekten yanlış yaptı.** Yanlış aracı seçti, yanlış değer gönderdi ya da sunucu yanlış cevap verdi.
  Testin işi budur: bir sorun buldunuz. Çoğu zaman çözüm sunucudadır: aracın **açıklaması** ya da parametre adları
  modelin doğru aracı seçmesine yetmiyordur. Sunucuyu geliştiren ekibe öğenin kaydını gösterin.
- **Test yanlış bir şey bekliyordu.** Beklenti hatalıydı (örneğin model para birimini `usd` yerine `USD` gönderdi
  ve ikisi de kabul edilebilir). Panoda bir taslağın beklentisi değiştirilemez; aynı testi sayfanın üstündeki
  **Elle yaz** ile doğru beklentiyle yeniden yazın ve bundan sonra onu çalıştırın.

Aynı testi birkaç kez çalıştırıp farklı sonuç alırsanız şaşırmayın: modeller her seferinde aynı davranmaz. Önemli
testleri birkaç kez çalıştırın; arada bir kalan bir test de bir bulgudur.

### C8. Öteki sayfalar: şimdilik gerekmeyenler

| Sayfa | Ne için | Ne zaman gerekir |
|---|---|---|
| **Sonuçlar** | Bütün çalıştırmaların listesi. | Eski bir sonuca dönmek istediğinizde. |
| **Sonuçlar → Bilinen hatalar** | Nedenine göre işaretlediğiniz hatalar: sunucu hatası, düzeltilecek test, bilinen sorun. | Kalan test sayısı artıp takip etmek zorlaştığında. |
| **Testler → Kayıtlı seçimler** | Birlikte çalıştırmak istediğiniz testlere bir ad vermek ("hızlı kontrol"). | Aynı testleri sık sık çalıştırmaya başladığınızda. |
| **Kalite** (Sürüm kararı, Test setleri, Kalite eşiği) | Onaylı testlerden değişmez bir set oluşturmak ve "bu sürüm canlıya çıkabilir mi" kararını kayda geçirmek. | Sunucunun bir sürümü için resmî karar gerektiğinde. |

### C9. Sık karşılaşılanlar

| Gördüğünüz | Nedeni ve çözümü |
|---|---|
| Bir iş 20 saniyeden uzun bekliyor ve sarı bir uyarı çıkıyor | Uyarı nedenini söyler. "Çalışan hiçbir worker yok": A4'teki pencere kapalı. "Bir worker başlamış ama çalışamıyor": worker RabbitMQ'ya giremiyor; `start` penceresindeki `!` satırına ve A4'ün "Olmadıysa" tablosuna bakın. "… havuzunda bekliyor ve o havuzda çalışan worker yok": sunucunun bağlantısında **Worker havuzu** alanını `local` yapın. "Worker başka işlerle meşgul": bekleyin; yapay zekâ ile yapılan işler birkaç dakika sürebilir. |
| "Yapay zekâ modeli bu sefer kullanılabilir bir asistan testi yazamadı" | Yeniden deneyin; isteğinizde araçların adını geçirin ya da daha güçlü bir model seçin. |
| Sayfa projede yapay zekâ modeli olmadığını söylüyor | B3'te proje seçilmemiş: formu projeyi seçerek yeniden doldurun. |
| Bütün testler "araç kuralı engelledi" | B8 yapılmamış: araçlar hâlâ engelli. |
| Bütün testler "değerlendirilmedi" | C4 yapılmamış: testler onaylanmamış. |
| Testler "hata" veriyor ve gerekçede model ya da servis geçiyor | Yapay zekâ servisi cevap vermiyor ya da token'ı reddediyor. **Yönetim → Yapay zekâ modelleri → Token'ı değiştir.** |

---

## Bölüm D — Günlük kullanım

**Başlatmak:** paket klasöründe `start.cmd` (ya da `dotnet start\start.dll`). Pencere açık kaldıkça çalışır.

**Durdurmak:** o pencerede **Ctrl+C**. Pencere beklenmedik biçimde kapandıysa: `start.cmd --stop`

**Şifreyi unuttuysanız:** A5'teki klasörde `settings.local.json` dosyasının `AdminPassword` satırı.
Panoda şifrenizi değiştirdiyseniz o satır eski şifreyi gösterir.

**Boş bir veritabanıyla yeniden başlamak:** durdurun, `setup`'ı `--sql` ile ve yeni bir veritabanı adıyla çalıştırın,
sonra başlatın. Eski şifre yeni veritabanında geçmez; `start` yenisini bir kez yazar. Eski veritabanı silinmez, önceki
ayarlarınız da A5'teki klasörde `settings.before-….json` adıyla kalır.

**Yeni bir pakete geçmek:**

1. Çalışıyorsa durdurun (Ctrl+C).
2. Yeni ZIP'i **aynı klasörün üstüne** ayıklayın; "dosyaları değiştir" sorusuna evet deyin.
3. `setup.cmd` yazın (seçenek yazmanız gerekmez; önceki bilgiler hatırlanır). Veritabanı güncellenir, içindeki hiçbir
   şey silinmez.
4. `start.cmd` ile başlatın.

Ayarlarınız paket klasöründe durmadığı için (A5) klasörü silip yeniden açmak da güvenlidir. Eski bir paketten
geliyorsanız ve ayarlarınız hâlâ paket klasöründeki `.local` klasöründeyse: klasörü **silmeden**, üstüne ayıklayın;
`setup` ayarları bir kereliğine A5'teki yere taşır ve bunu ekrana yazar.

### Bu kurulum ile şirket kurulumu: aynı ürün, farklı çevre

Bu pakette çalışan pano, Api ve worker, bir şirketin sunucularına kurulan MCP TestLab ile aynı programlardır.
Burada yazdığınız testler, gördüğünüz sayfalar ve sonuçların hesaplanışı orada da aynıdır;
[Kullanım Rehberi](KULLANIM.md) iki kurulum için de geçerlidir. Farklı olanlar:

| | Bu kurulum (tek bilgisayar) | Şirket kurulumu |
|---|---|---|
| Panoyu kim açar | Yalnızca bu bilgisayarı kullanan kişi (`https://localhost:8443`) | Ağdaki herkes, şirketin verdiği adresten |
| Giriş | Ürünün kendi hesapları; ilk hesap `admin` | Şirket hesabı, ürünün kendi hesapları ya da ikisi |
| Onay | Tek adım: testi yazdıran kişi okur ve onaylar | İki kişi (varsayılan): testi yazan kişi onaylayamaz |
| Worker | Bir tane, bu bilgisayarda | İstenen sayıda, ağ bölgelerine göre |
| Ne zaman çalışır | `start` penceresi açıkken | Sürekli |
| HTTPS sertifikası | Yalnızca bu bilgisayarda geçerli | Şirketin sertifikası |

Bunların kullanırken anlamı:

- **Tek başınıza her şeyi yapabilirsiniz.** Bu kurulumda bir testi yazdıran kişi onu okuyup onaylar; ikinci bir kişi
  aranmaz. Kimin yazdığı ve kimin onayladığı denetim kaydına yazılır.
- **Bu bilgisayarı birkaç kişi kullanacaksa** ve bir testi yazan kişinin onu onaylayamamasını istiyorsanız: A5'teki
  klasörde `settings.local.json` dosyasına `"FourEyes": true` yazıp yeniden başlatın. İkinci kişiyi **Yönetim →
  Kullanıcılar → Yeni kullanıcı** ile ekleyin (pano geçici bir şifre üretir ve bir kez gösterir; kişi ilk girişte
  kendi şifresini belirler), sonra projenizde **Ayarlar → Üyeler**'den ona bir rol verin.
- **Panonun adresi başkasına gönderilemez:** `localhost` yalnızca bu bilgisayarı gösterir.
- **Ekipçe çalışılacaksa** doğru yer şirket kurulumudur: [Kurulum Rehberi](KURULUM.md), 3–6. bölümler.

Ekranların tamamı ve sürüm kararları için: [Kullanım Rehberi](KULLANIM.md). Sözcükler için: [Sözlük](SOZLUK.md).
Bütün belgelerin listesi: [Belgeler](README.md).
