# MCP TestLab — Terimler Sözlüğü

Bu sözlük, MCP TestLab'ın belgelerinde, ekranlarında ve ayarlarında geçen teknik terimleri sade bir dille anlatır.
Her terimde önce ne olduğu, sonra **"Bu üründe"** başlığıyla MCP TestLab'da nerede ve neden kullanıldığı yazılıdır.

Terimler konularına göre gruplanmıştır:

1. [MCP ve test kavramları](#1-mcp-ve-test-kavramları)
2. [Sonuçları okumak](#2-sonuçları-okumak)
3. [Giriş ve kimlik](#3-giriş-ve-kimlik)
4. [Web güvenliği](#4-web-güvenliği)
5. [Veri ve gizli bilgilerin korunması](#5-veri-ve-gizli-bilgilerin-korunması)
6. [Güvenlik testleri ve tedarik zinciri](#6-güvenlik-testleri-ve-tedarik-zinciri)
7. [Altyapı ve kurulum](#7-altyapı-ve-kurulum)
8. [Veritabanı ve kayıtlar](#8-veritabanı-ve-kayıtlar)
9. [Geliştirme süreci](#9-geliştirme-süreci)

---

## 1. MCP ve test kavramları

### MCP (Model Context Protocol)
Yapay zekâ modellerinin dış sistemleri (veritabanları, şirket uygulamaları, servisler) kullanabilmesi için tanımlanmış
açık bir protokoldür. Bir modelin "müşteri ara", "ödeme sorgula" gibi işleri yapabilmesini standart bir yolla sağlar.
**Bu üründe:** MCP TestLab'ın test ettiği şey MCP sunucularıdır.

### MCP sunucusu
Bir sistemin yeteneklerini MCP üzerinden sunan servis. Örneğin bir ödeme sistemi, `get_payment` adlı bir aracı MCP sunucusu
olarak yayımlar. **Bu üründe:** "Sunucular" sekmesinde kaydedilir; her ortam (geliştirme, test, canlı) için ayrı adresi
ve giriş bilgisi olabilir.

### Araç (tool)
MCP sunucusunun sunduğu tek bir işlem; adı, açıklaması ve aldığı parametreleri vardır. **Bu üründe:** keşif ile
bulunan araçlar listelenir ve her biri sınıflandırılır (salt okunur, veri değiştirir, veri siler). Kimsenin
sınıflandırmadığı araçlar engellidir.

### Keşif (discovery)
MCP sunucusuna bağlanıp hangi araçları sunduğunu, protokolü doğru uygulayıp uygulamadığını öğrenme işlemi.
**Bu üründe:** sunucu eklenince kendiliğinden yapılır; **Bağlan ve yenile** düğmesi yineler. Sonuç, araç listesi
ve uyumluluk bulgularıdır.

### Aktarım (transport): stdio, Streamable HTTP, SSE
MCP mesajlarının nasıl taşındığı. **stdio**: sunucu bir program olarak çalıştırılır, mesajlar programın giriş/çıkışından
geçer (genelde yerel kullanım). **Streamable HTTP**: sunucu bir web adresinden hizmet verir; güncel standart budur.
**SSE (Server-Sent Events)**: eski HTTP yöntemi, yalnızca eski sunucular için. **Bu üründe:** merkezi platform HTTP
türlerini kullanır; stdio CLI ve VS Code ile yerelde çalışır.

### LLM (büyük dil modeli) ve model sağlayıcı
LLM, metin anlayıp üreten yapay zekâ modelidir (GPT, Claude, Gemini, Qwen gibi). Model sağlayıcı, modeli çalıştıran
servistir (kurum içi bir model geçidi, Azure OpenAI, Ollama…). **Bu üründe:** panoda "yapay zekâ servisi" diye geçer ve **Yönetim → Yapay zekâ modelleri** sayfasında tanımlanır;
yalnızca ajan senaryoları, yapay zekâ ile senaryo taslağı ve yapay zekâ hakem için gerekir.

### Senaryo
Tek bir test: sunucuya ya da modele ne yapılacağı ve doğru sonucun nasıl görüneceği. Üç türü vardır:
- **Protokol senaryosu:** sunucunun MCP kurallarına uyup uymadığını sınar.
- **Fonksiyonel (deterministik) senaryo:** bir aracı belirli parametrelerle doğrudan çağırır ve sonucu kontrol eder. Model
  gerekmez.
- **Ajan (agentic) senaryo:** modele bir görev verilir ("Bu müşterinin son ödemesini bul"); modelin doğru aracı doğru
  parametrelerle seçip seçmediği ve doğru cevabı verip vermediği ölçülür.

**Bu üründe:** panoda kısaca **test** denir ve **Testler** sayfasında yazılır; YAML dosyası olarak da tutulabilir.

### Doğrulama (assertion)
Senaryodaki tek bir kontrol: "get_payment çağrılmalı", "cevapta 80 dolar geçmeli", "yanıt 2 saniyeden kısa olmalı" gibi.
**Engelleyici** doğrulama başarısız olursa senaryo kalır; **tavsiye niteliğindeki** doğrulama sadece bilgi verir.

### Kabul kriteri
İş tarafının dilinde yazılmış beklenti ("Müşteri doğru iade tutarını görür"). Bir veya birkaç doğrulamaya bağlanır;
böylece hangi iş beklentisinin karşılandığı raporlanır.

### Onay (review) akışı
Bir senaryo taslak olarak başlar, incelemeye gönderilir ve yetkili biri onaylayınca test sayılır. Yapay zekânın yazdığı
taslaklar da bu akıştan geçmeden test sayılmaz.

### Test seti (golden dataset)
Tekrar tekrar çalıştırılan, **dondurulmuş** bir onaylı senaryo listesi. Bir sürüm yayımlandığında içeriği bir daha
değişmez; böylece sunucunun farklı sürümleri tam olarak aynı testlerle karşılaştırılır.

### Kayıtlı seçim (suite)
Birlikte çalıştırılmak üzere bir ad altında saklanan testler. Test setinden farkı, dondurulmamasıdır. **Bu üründe:**
**Testler** sayfasında kaydedilir; komut satırında `--suite` ile çalıştırılır.

### Deneme (trial)
Aynı senaryonun bir çalıştırmada kaç kez tekrarlandığı. Modeller her seferinde aynı davranmayabildiği için ajan
senaryoları genelde birkaç deneme ile çalıştırılır.

### Çalıştırma / koşu (execution, run)
Bir grup senaryonun belirli bir sunucu ve ortama karşı çalıştırılması. **Bu üründe:** **Sonuçlar** sayfasında
listelenir.

### Worker
Testleri asıl çalıştıran arka plan programı. Api işi kuyruğa koyar, worker alır, MCP sunucusuna bağlanır, sonucu geri
yollar. **Bu üründe:** "Worker'lar" sayfasında görünür; birden çok worker paralel çalışabilir.

### Worker havuzu (pool)
Aynı ağ bölgesindeki worker'ların grubu. Örneğin yalnızca belirli bir ağdan erişilebilen bir sunucu için o ağda çalışan
bir havuz tanımlanır.

### Araç kuralı (tool policy)
Her aracın testlerde nasıl ele alınacağı: **izin ver** (gerçekten çağrılır), **taklit et / stub** (çağrılmaz, hazır bir
cevap döner), **engelle** (çağrılmaz). Veri değiştiren araçların yanlışlıkla çağrılmasını önler.

### Uyumluluk kuralları (conformance) ve lint
Uyumluluk kuralları, sunucunun MCP protokolünü doğru uygulayıp uygulamadığını kontrol eder (28 kural). Lint, araç
tanımlarının kalitesine bakar: açıklaması var mı, parametreleri belirsiz mi gibi.

### Maskeleme
Kayıtlarda ve raporlarda gizli değerlerin (şifre, token, kart numarası…) yerine `***` benzeri yer tutucuların konması.

---

## 2. Sonuçları okumak

### Sonuç (verdict): geçti, kaldı, hata
**Geçti:** tüm engelleyici doğrulamalar sağlandı. **Kaldı:** sunucu ya da model beklenen şeyi yapmadı. **Hata:** test
değerlendirilemedi (bağlantı koptu, worker durdu gibi); bu, sunucunun suçu olmayabilir.

### Kalite eşiği (quality gate)
Bir çalıştırmanın "yeterince iyi" sayılması için kurallar: "başarı oranı en az %95", "araç gecikmesi 2 saniyeden az"
gibi. Sonuç: eşiği geçti, geçemedi ya da belirsiz.

### Referans çalıştırma (baseline)
Karşılaştırma için "iyi bilinen" kabul edilen önceki çalıştırma. Yeni sürüm bununla kıyaslanır.

### Gerileme (regression)
Daha önce geçen bir testin yeni sürümde kalması ya da ölçümlerin kötüleşmesi. Ürün, farkın istatistiksel olarak anlamlı
olup olmadığını da hesaplar.

### Kararsız test (flaky)
Aynı koşullarda bazen geçip bazen kalan test. Genelde ajan senaryolarında modelin değişken davranışından kaynaklanır.

### Başarı oranı ve %95 güven aralığı (Wilson)
Başarı oranı geçen denemelerin oranıdır. Az sayıda denemede bu oran yanıltıcı olabilir; güven aralığı gerçek oranın
büyük olasılıkla hangi aralıkta olduğunu söyler. Örneğin 1/1 geçti için "%21–%100": tek denemeyle kesin bir şey
söylenemez demektir.

### Hata inceleme (triage)
Kalan testlerin nedenine göre işaretlenmesi: sunucu hatası, düzeltilecek test, bilinen sorun.

### Sürüm hazırlığı (release readiness)
Bir sunucu sürümünün canlıya çıkıp çıkamayacağına dair özet: kalite eşiği sonucu, geçmiş sürümle fark, açık sorunlar ve
kararı veren kişinin onayı.

### Kapsam (coverage)
Onaylı senaryoların hangi araçları ve gereksinimleri test ettiği, hangilerinin hiç test edilmediği.

### Metrikler
Çalıştırmadan çıkan ölçümler: araç seçimi doğruluğu, argüman doğruluğu, çıktı doğruluğu, araç ve model gecikmesi
(medyan, p95 = isteklerin %95'inin bu süreden kısa olduğu değer), token kullanımı.

---

## 3. Giriş ve kimlik

### Kimlik doğrulama ve yetkilendirme
**Kimlik doğrulama (authentication):** "Sen kimsin?" sorusu; giriş yapmak. **Yetkilendirme (authorization):** "Bunu
yapmaya iznin var mı?" sorusu; rol ve izinler.

### IdP (kimlik sağlayıcı)
Şirketteki kullanıcıların girişini yöneten merkezi sistem: Microsoft Entra ID (eski adı Azure AD), Okta, Google
Workspace, Keycloak, Authentik gibi. Kullanıcı şifresini yalnızca IdP bilir; diğer uygulamalar IdP'ye "bu kişi kim?" diye
sorar. **Bu üründe:** isteğe bağlıdır. Şirketin IdP'si varsa ona bağlanılır; yoksa ürünün kendi kullanıcı girişi
(dahili hesaplar) kullanılır.

### Keycloak
Açık kaynak bir IdP. **Bu üründe:** yalnızca geliştirme ortamında "deneme giriş sunucusu" olarak kullanılır; ürün
Keycloak'a bağlı değildir.

### OAuth 2.0 / 2.1
Bir uygulamanın, kullanıcının şifresini bilmeden onun adına başka bir servise erişmesini sağlayan standart. "Bu
uygulamaya şu izinleri veriyor musunuz?" ekranları OAuth'tur. 2.1, güvenli olmayan eski seçenekleri kaldıran güncel
sürümüdür. **Bu üründe:** kişi adına çalışan MCP sunucularına bağlanmak için kullanılır (`auth: { type: oauth }`).

### OIDC (OpenID Connect)
OAuth'un üzerine "kişinin kim olduğunu" söyleyen katman. "Microsoft hesabıyla giriş yap" düğmeleri genelde OIDC'dir.
**Bu üründe:** şirket IdP'siyle giriş OIDC ile yapılır; herhangi bir OIDC uyumlu sistem çalışır.

### Token: erişim, yenileme, kimlik (access, refresh, ID token)
Token, bir yetkiyi taşıyan dijital belgedir. **Erişim token'ı** kısa ömürlüdür (dakikalar), bir servisi çağırmak için
gösterilir. **Yenileme token'ı** uzun ömürlüdür, yeni erişim token'ı almak için kullanılır; bu yüzden şifre kadar
değerlidir. **Kimlik token'ı (ID token)** kişinin kim olduğunu söyler.

### JWT
Token'ların yaygın bir biçimi: içinde kim olduğu, kime verildiği ve ne zaman biteceği yazan, imzalı bir metin. İmza
sayesinde değiştirilemez.

### PKCE
OAuth girişinde, giriş kodunun yolda çalınıp başkası tarafından kullanılmasını önleyen ek adım. Uygulama girişe
başlarken gizli bir değer üretir, sonunda onu kanıtlar.

### Cihaz kodu akışı (device flow)
Tarayıcısı olmayan bir programın giriş yöntemi: program bir kod ve adres gösterir, kişi başka bir cihazdaki tarayıcıda
girişi tamamlar (televizyon uygulamalarındaki gibi).

### API token: kişisel ve CI token
Programların (CLI, VS Code, CI pipeline) platformu çağırmak için kullandığı token. `sntp_` ile başlayanlar kişiseldir ve
sahibinin izinlerinden fazlasını veremez; `sntc_` ile başlayanlar bir projenin CI'ı içindir. Hepsinin bitiş tarihi vardır
ve iptal edilebilir. Veritabanında token'ın kendisi değil, yalnızca özeti (hash) saklanır.

### RBAC (rol tabanlı yetkilendirme)
İzinlerin tek tek kişilere değil rollere verilmesi: Görüntüleyici, Test uzmanı, QA lideri, Proje sahibi, Platform
yöneticisi. Kişiye rol verilir, rol izinleri getirir. **Bu üründe:** rol hem platform genelinde hem proje bazında
verilebilir.

### En az yetki (least privilege)
Her kişiye ve programa yalnızca işini yapmaya yetecek kadar izin vermek. Örneğin bir CI token'ı yalnızca test
çalıştırabilir, kullanıcı yönetemez.

### Dahili (yerel) hesap
Şirketin giriş sistemi yerine MCP TestLab'ın kendi tuttuğu kullanıcı adı ve şifre. **Bu üründe:** isteğe bağlıdır;
yönetici kullanıcıyı oluşturur, kişi ilk girişte geçici şifresini kendi şifresiyle değiştirir.

### Geçici şifre
Yöneticinin oluşturduğu ve yalnızca bir kez gösterilen şifre. Kişi bununla girince hemen yenisini belirlemek
zorundadır; böylece yönetici kişinin gerçek şifresini hiç bilmez.

### PBKDF2 (şifre özeti)
Şifreyi saklamak için kullanılan, kasıtlı olarak yavaş bir özet yöntemi. Her şifreye rastgele bir "tuz" eklenir ve işlem
binlerce kez tekrarlanır; veritabanı çalınsa bile şifreleri tek tek tahmin etmek çok pahalı olur. **Bu üründe:**
PBKDF2-SHA512, 210.000 tur.

### Worker anahtarı
Şirkette giriş sistemi yoksa worker'ın kimliğini kanıtladığı uzun, rastgele anahtar (`sntw_` ile başlar). Yönetici
Worker'lar sayfasında oluşturur; yalnızca seçilen havuzlarda geçerlidir ve iptal edilebilir.

### Hesap kilitleme (lockout)
Art arda yanlış şifre girildiğinde hesabın bir süre kilitlenmesi; şifre tahmin saldırılarını yavaşlatır.

---

## 4. Web güvenliği

### BFF (Backend for Frontend)
Tarayıcıdaki uygulamanın token'ları kendisi tutmak yerine, kendi sunucusuna (backend) bıraktığı tasarım. Tarayıcıda
yalnızca bir oturum çerezi kalır; JavaScript bu çereze erişemez. Böylece sayfaya zararlı bir kod sızsa bile token
çalınamaz. **Bu üründe:** pano bu şekilde çalışır; tarayıcıda hiç token bulunmaz.

### Oturum çerezi (cookie): HttpOnly, Secure, SameSite
Çerez, tarayıcının siteye her istekte geri gönderdiği küçük bilgidir. **HttpOnly:** JavaScript okuyamaz. **Secure:**
yalnızca şifreli bağlantıyla (HTTPS) gider. **SameSite=Strict:** başka bir siteden gelen isteklerle gönderilmez. **Bu
üründe:** oturum çerezi bu üçünü de kullanır ve en fazla 8 saat geçerlidir.

### CSRF ve anti-forgery token
**CSRF (siteler arası istek sahteciliği):** başka bir sitenin, sizin açık oturumunuzu kullanarak sizin adınıza istek
göndermesi. **Anti-forgery token:** buna karşı önlem. Sayfa her değişiklik isteğinde gizli bir değer gönderir; kötü
niyetli site bu değeri bilemez. **Bu üründe:** panodan yapılan her değişiklik bu değeri ister.

### XSS (siteler arası betik çalıştırma)
Saldırganın sayfaya kendi JavaScript kodunu sokması. Başarılı olursa kullanıcı adına işlem yapabilir.

### CSP (Content Security Policy — İçerik Güvenlik Politikası)
Sunucunun tarayıcıya "bu sayfada yalnızca şu kaynaklardan gelen kodu çalıştır" dediği kural listesi. XSS'e karşı en güçlü
önlemlerden biridir: sayfaya kod sızsa bile tarayıcı çalıştırmaz. **Bu üründe:** çok sıkı bir CSP kullanılır; yalnızca
ürünün kendi dosyaları ve her istekte yeniden üretilen bir **nonce** taşıyan kodlar çalışır.

### Nonce
Yalnızca bir kez kullanılan rastgele değer. CSP'de "bu isteğe ait kod" işareti olarak kullanılır; saldırgan önceden
bilemez.

### HTTPS, TLS ve sertifika
**TLS**, bağlantıyı şifreleyen protokoldür; **HTTPS** web'in TLS ile şifrelenmiş hâlidir. **Sertifika**, sunucunun
gerçekten iddia ettiği sunucu olduğunu kanıtlar; bir **sertifika otoritesi (CA)** tarafından imzalanır. **Bu üründe:**
tüm bağlantılar HTTPS'tir; geliştirme ortamı kendi CA'sını üretir.

### HSTS
Tarayıcıya "bu siteye her zaman HTTPS ile gel" diyen başlık; şifresiz bağlantıya düşürme saldırılarını önler.

### Güvenlik başlıkları: COOP, COEP, CORP, Permissions-Policy, X-Frame-Options
Sunucunun her yanıta eklediği ek korumalar. **COOP/COEP/CORP:** sayfanın başka sitelerle aynı tarayıcı işleminde
çalışmasını ve kaynaklarının başka sitelerce yüklenmesini engeller. **Permissions-Policy:** kamera, mikrofon, konum gibi
özellikleri kapatır. **X-Frame-Options / frame-ancestors:** sayfanın başka bir sitenin içine gömülmesini (tıklama
tuzağı, clickjacking) engeller.

### Rate limiting (istek sınırlama) ve 429
Bir kişinin ya da token'ın belirli sürede yapabileceği istek sayısının sınırlanması. Sınır aşılınca sunucu
**429 Too Many Requests** döner. **Bu üründe:** Api bunu uygular; CLI 429 alınca bekleyip tekrar dener.

---

## 5. Veri ve gizli bilgilerin korunması

### Gizli değer (secret)
Şifre, API anahtarı, token gibi açığa çıkmaması gereken değer. **Bu üründe:** "Gizli değerler" sayfasında saklanır;
yalnızca yazılabilir (kimse geri okuyamaz), şifrelenmiş durur ve yalnızca bağlandığı sunucu adresine gönderilir.
Yapılandırma dosyalarında gizli değerin kendisi değil `${secret:AD}` biçiminde adı yazılır.

### Gizli değer bağlama (binding)
Bir gizli değerin hangi sunucu ortamına (ve hangi adrese) gönderilebileceğinin tanımı. Sunucunun adresi değişirse bağ
otomatik bozulur; böylece gizli değer yanlış yere gitmez.

### Data Protection anahtar halkası
.NET'in şifreleme anahtarlarını yöneten mekanizması. **Bu üründe:** oturumlar ve gizli değerler bu anahtarlarla
şifrelenir; anahtarlar veritabanında, bir X.509 sertifikasıyla korunarak saklanır. Sertifika olmadan veritabanı kopyası
tek başına işe yaramaz.

### Hash (özet)
Bir veriden üretilen, geri çevrilemeyen sabit uzunlukta parmak izi. Aynı girdi hep aynı özeti verir. Şifreler ve
token'lar kendileri değil özetleri saklanarak korunur.

### Hash zinciri (denetim kaydında)
Her kaydın özetine bir önceki kaydın özetinin de katılması. Aradan bir kayıt silinir ya da değiştirilirse zincir
kırılır ve "Zinciri doğrula" bunu yakalar.

### Veri sınıfı
Verinin ne kadar hassas olduğu: Herkese açık, Kurum içi, Gizli, Çok gizli. **Bu üründe:** bir projenin verisi, en
yüksek veri sınıfı daha düşük olan bir model sağlayıcıya gönderilmez.

### SSRF ve egress (dışarı çıkış) kontrolü
**SSRF:** saldırganın sunucuyu, kendisinin erişemeyeceği iç adreslere istek atmaya kandırması. **Egress kontrolü:**
bir programın dışarıya hangi adreslere bağlanabileceğinin sınırlanması. **Bu üründe:** worker'lar yalnızca "Ağ
kuralları" sayfasında izin verilen adres ve portlara bağlanabilir; platformun kendi iç ağları her zaman yasaktır.

### Saklama süresi (retention) ve yasal saklama (legal hold)
**Saklama süresi:** kayıtların ne kadar tutulacağı (ham mesajlar 30 gün, iz ayrıntıları 90 gün, özetler 2 yıl,
denetim kaydı en az 7 yıl). **Yasal saklama:** bir çalıştırmanın kanıtlarının, süre dolsa bile silinmemesi için konan
işaret.

---

## 6. Güvenlik testleri ve tedarik zinciri

### Tehdit modeli
Sisteme kimin, nereden, nasıl saldırabileceğinin ve her birine karşı hangi önlemin alındığının listesi.
**Bu üründe:** `docs/SECURITY.md` içindedir.

### DAST ve OWASP ZAP
**DAST (dinamik uygulama güvenlik testi):** çalışan uygulamaya dışarıdan saldırgan gibi istekler gönderip açık arama.
**OWASP ZAP:** bunu yapan açık kaynak araç. **Bu üründe:** pasif ZAP taraması yapıldı (0 uyarı); oturum açılmış
hâlde aktif tarama ve sızma testi kurulum yapan kurumun güvenlik ekibine kalır.

### Sızma testi (penetration test)
Güvenlik uzmanlarının sisteme gerçekten saldırmayı denediği test. Henüz yapılmadı.

### SAST
Kaynak kodu çalıştırmadan inceleyip güvenlik hatası arama. Derleyici uyarıları ve mimari testler bunun bir kısmını
karşılar.

### SBOM (Software Bill of Materials — yazılım malzeme listesi)
Ürünün içindeki tüm üçüncü taraf paketlerin adı, sürümü ve lisansıyla listesi; bir yemeğin içindekiler etiketi gibi.
Yeni bir güvenlik açığı duyurulduğunda "bizde bu paket var mı?" sorusuna dakikalar içinde cevap verir.
**Bu üründe:** her CI çalıştırmasında `artifacts/sbom/` altına CycloneDX biçiminde üretilir.

### CVE ve güvenlik açığı denetimi
**CVE:** yayımlanmış her güvenlik açığına verilen numara. **Bu üründe:** CI, NuGet ve npm paketlerini bilinen açıklara
karşı denetler; açık bulursa durur.

### Lisans denetimi
CI'da her bağımlılığın lisansının izin verilen listede olup olmadığına bakan kontrol. İzinsiz bir lisans (örneğin
ticari ya da güçlü copyleft) eklenirse derleme durur.

### İmaj taraması (örneğin Trivy)
Docker imajlarının içindeki işletim sistemi paketlerinde bilinen açık aranması. **Bu üründe:** henüz yapılmadı;
kurulum yapan kurumun pipeline'ına bırakıldı.

### İmaj ve paket imzalama
Yayımlanan imajın ve VS Code paketinin gerçekten ürünün ekibinden geldiğini ve değiştirilmediğini kanıtlayan dijital
imza. İmza anahtarı kurumda olduğu için kurulum yapan kurumun pipeline'ında yapılır.

### WCAG ve axe
**WCAG 2.2 AA:** web sayfalarının görme, işitme ya da hareket engelli kişiler tarafından da kullanılabilmesi için
uluslararası erişilebilirlik standardı. **axe:** bu kurallara uyumu otomatik kontrol eden araç. **Bu üründe:** her pano
sayfası İngilizce ve Türkçe olarak gerçek bir Chrome'da axe ile denetlenir.

---

## 7. Altyapı ve kurulum

### Api
Ürünün merkezi sunucu uygulaması: panoyu sunar, istekleri karşılar, veritabanına yazar, işleri kuyruğa koyar.

### Docker, imaj ve container
**Docker:** uygulamaları gereken her şeyle birlikte paketleyip her makinede aynı şekilde çalıştıran teknoloji.
**İmaj:** paketin kendisi (bir kurulum dosyası gibi). **Container:** imajın çalışan hâli.

### Docker Compose
Birden çok container'ı (Api, worker, veritabanı, kuyruk…) tek bir dosyayla birlikte başlatan araç. **Bu üründe:**
geliştirme ve deneme kurulumu `deployment/compose` altındadır.

### Kubernetes, OpenShift ve Helm
**Kubernetes:** container'ları çok sayıda sunucuda çalıştıran, düşeni yeniden başlatan, yükü dağıtan platform.
**OpenShift:** Red Hat'in kurumsal Kubernetes dağıtımı. **Helm:** Kubernetes için kurulum paketi biçimi ("chart").
**Bu üründe:** `deployment/helm/mcp-sentinel` altında bir Helm chart var. Giriş sistemi olmadan, bilgisayardaki tek
makineli bir deneme Kubernetes'ine (kind) kurulup çalıştırıldı. Bir şirketin gerçek kümesine henüz kurulmadı.

### RabbitMQ ve mesaj kuyruğu
Programlar arasında iş taşıyan aracı. Api işi kuyruğa koyar, boştaki worker alır; bir worker çökerse iş kaybolmaz,
başkasına verilir.

### Outbox
Veritabanı değişikliği ile kuyruğa mesaj gönderilmesinin birlikte ya hep ya hiç olmasını sağlayan yöntem. Mesaj önce
veritabanına yazılır, sonra gönderilir; böylece "kayıt oldu ama iş gönderilmedi" durumu yaşanmaz.

### Lider seçimi (leader election)
Birden çok Api kopyası çalışırken zamanlanmış işleri (temizlik, zaman aşımı kontrolü) yalnızca birinin yapmasını
sağlayan düzen.

### Reaper
Yanıt vermeyi kesmiş worker'ların üzerindeki işleri tespit edip başka worker'a veren arka plan görevi.

### Heartbeat (yaşam sinyali)
Worker'ın düzenli aralıklarla "buradayım" demesi. Sinyal kesilirse worker canlı sayılmaz.

### Health endpoint (sağlık kontrolü)
`/health/live` ve `/health/ready` adresleri: uygulamanın çalışıp çalışmadığını ve veritabanı, kuyruk gibi bağımlılıklarına
ulaşıp ulaşamadığını söyler. Kubernetes ve yük dengeleyiciler bunları kullanır.

### OpenTelemetry (OTLP)
Uygulamanın log, metrik ve iz (trace) verilerini standart bir biçimde dışarı aktarması. Şirketin izleme sistemi
(Grafana, Splunk, Elastic…) bu verileri toplar.

### Runbook
Operasyon ekibi için adım adım "şu olursa şunu yap" kılavuzu. **Bu üründe:** `docs/runbooks/` altındadır.

### Ortam (environment) ve canlıya benzer ortam
Bir sunucunun geliştirme, test, canlı gibi kopyaları. "Canlıya benzer" (production-like) işaretli ortamlarda daha sıkı
kurallar geçerlidir: sınıflandırılmamış araçlara izin verilemez.

---

## 8. Veritabanı ve kayıtlar

### SQL Server
Microsoft'un ilişkisel veritabanı. **Bu üründe:** tek veritabanıdır; ayrı bir veritabanı eklenmez.

### Migration (şema güncellemesi)
Veritabanı yapısındaki değişikliklerin sırayla uygulanan adımlar hâlinde tutulması. Yeni sürüm kurulurken eksik adımlar
uygulanır. **Bu üründe:** "migrator" imajı bu işi yapar.

### EF Core
.NET'in veritabanı erişim kütüphanesi; migration'ları da o üretir.

### Temporal tablo
Bir kaydın geçmiş hâllerini otomatik tutan SQL Server tablosu. Örneğin geri alınmış bir rol atamasının ne zaman
verildiği de görülebilir.

### Yedekleme ve geri yükleme provası
Yedeğin gerçekten geri yüklenebildiğinin düzenli olarak denenmesi. Denenmemiş yedek, yedek sayılmaz.

### Denetim kaydı (audit log)
Kim, ne zaman, neyi değiştirdi kayıtları. **Bu üründe:** her değişiklikle aynı işlemde yazılır, değiştirilemez ve hash
zinciriyle korunur.

### ETag ve If-Match
Bir kaydın sürüm işareti. Düzenleme gönderilirken "ben şu sürümü değiştiriyorum" denir; arada başkası değiştirdiyse
istek reddedilir. Böylece iki kişinin değişikliği birbirini ezmez.

---

## 9. Geliştirme süreci

### CI/CD ve pipeline
**CI (sürekli entegrasyon):** her değişiklikte kodun otomatik derlenip test edilmesi. **CD (sürekli teslim):** sonucun
otomatik kurulması. **Pipeline:** bu adımların sırası. **Bu üründe:** `scripts/ci.sh` tüm kontrolleri çalıştırır;
Azure DevOps ve GitLab şablonları `deployment/ci` altındadır.

### CLI
Komut satırı aracı: `sentinel validate`, `sentinel run`, `sentinel discover` gibi komutlar. Geliştiriciler ve CI
pipeline'ları kullanır.

### VS Code eklentisi
Senaryo dosyalarını VS Code içinde doğrulayan, tek tıkla çalıştıran eklenti.

### OpenAPI
Api'nin tüm adreslerini ve veri biçimlerini anlatan makine tarafından okunabilir tanım. Pano bu tanımdan üretilen bir
istemciyle Api'yi çağırır.

### SPA (tek sayfalık uygulama)
Sayfa değişirken tarayıcının sayfayı baştan yüklemediği web uygulaması. Pano bir SPA'dır.

### i18n (çoklu dil desteği)
"internationalization" kelimesinin kısaltması (baş ve son harf arasında 18 harf var). Arayüz metinlerinin dillere göre
ayrı tutulması. **Bu üründe:** pano İngilizce ve Türkçedir.

### Kasıtlı bozma testi (mutation / deliberate break)
Bir güvenlik kuralının testinin gerçekten işe yaradığını görmek için kuralı geçici olarak bozup testin bunu yakaladığını
doğrulamak. Yakalamayan test yeniden yazılır.
