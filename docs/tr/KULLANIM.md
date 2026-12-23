# MCP TestLab — Kullanım Rehberi

Bu rehber, MCP TestLab'ı ilk kez kullanan biri için yazıldı: ürünün ne işe yaradığını, kimin ne yaptığını ve bir MCP
sunucusunu baştan sona nasıl test edeceğinizi anlatır. Bilmediğiniz bir terim görürseniz
[Terimler Sözlüğü](SOZLUK.md)'ne bakın. Kurulum için [Kurulum Rehberi](KURULUM.md)'ne bakın.

**Bu rehber her kurulum için geçerlidir.** Ürün tek bilgisayara paketle de, şirket sunucularına da kurulsa pano aynı
panodur: aynı sayfalar, aynı düğmeler, aynı kurallar. Kurulumlar arasındaki farklar (kim erişir, nasıl giriş yapılır,
kaç worker vardır) [Belgeler](README.md) sayfasındaki tabloda yazılıdır; bu rehberde bir şey yalnızca bir kurulum için
geçerliyse orada ayrıca söylenir.

## 1. Ürün ne işe yarar?

Şirketinizde yapay zekâ modellerinin kullanacağı MCP sunucuları geliştiriliyor olabilir: "sipariş ara", "stok sorgula",
"iade başlat" gibi araçlar sunan servisler. MCP TestLab bu sunucuların:

- MCP protokolünü doğru uygulayıp uygulamadığını,
- araçlarının doğru cevap verip vermediğini,
- farklı yapay zekâ modellerinin bu araçları doğru seçip doğru kullanıp kullanamadığını,
- yeni bir sürümde öncekine göre kötüleşip kötüleşmediğini

ölçer ve bir sürümün canlıya çıkıp çıkamayacağına karar vermek için kanıt üretir.

## 2. Kim ne yapar? (roller)

Roller proje bazında verilir; bir kişi farklı projelerde farklı rollere sahip olabilir.

| Rol | Ne yapabilir |
|---|---|
| **Görüntüleyici** (Viewer) | Projeyi, sunucuları, senaryoları ve sonuçları görür. |
| **Geliştirici** (Developer) | Sunucu bağlar, araçlarını getirir, senaryo yazar, test çalıştırır, hataları inceler. |
| **Test uzmanı** (Tester) | Senaryo yazar ve onaylar, test setlerini düzenler, test çalıştırır, hataları inceler. |
| **QA lideri** (QA Lead) | Test uzmanının yaptıklarına ek olarak test setlerini yayımlar, referans çalıştırmayı seçer, kalite eşiğini ayarlar, sürüm kararını verir. |
| **Proje sahibi** (Project Owner) | Projedeki her şeyi yönetir: üyeler, gizli değerler, araç kuralları, ayarlar, projeyi silme. |
| **CI servisi** (CI Service) | Yalnızca test çalıştırır ve sonuç okur; CI pipeline'ları için. |
| **Platform yöneticisi** (Platform Admin) | Tüm platformu yönetir: kullanıcılar, ekipler, yapay zekâ servisleri ve modelleri, worker'lar, ağ kuralları. |
| **Denetçi** (Auditor) | Yalnızca denetim kaydını okur. |

## 3. Ekranlar

Ekran koyu temayla açılır; üst çubuktaki güneş/ay düğmesi açık temaya geçirir (seçim hatırlanır). Üst çubukta
bulunduğunuz yer (Ana sayfa / proje / bölüm / sayfa), arama ve dil seçimi vardır. **Ctrl K** (Mac'te **⌘ K**) ile açılan
arama kutusuna bir sayfa ya da proje adının birkaç harfini yazıp Enter'a basarak oraya gidebilirsiniz. Sol menü,
sol üstteki düğmeyle yalnızca simgelere daraltılabilir; dar ekranlarda üst çubuktaki menü düğmesiyle açılır.

Menü işin sırasını izler: **sunucu → testler → sonuçlar → kalite.** Sol menüde:

| Menü | Sekmeler | Ne için |
|---|---|---|
| **Ana sayfa** | — | Dikkat isteyenler (bağlanılamayan sunucu, kalan çalıştırma), projeleriniz, son çalıştırmalar ve **Yeni proje**. |
| **Özet** | — | Açık projenin durumu: son çalıştırma, başarı oranı, sunucular ve son sonuçlar. Yeni bir projede yapılacak adımları gösterir. |
| **Sunucular** | — | MCP sunucusunu eklemek, araçlarını görmek ve testlerin hangilerini çağırabileceğine karar vermek. |
| **Testler** | — | Testleri yapay zekâya yazdırmak ya da elle yazmak, okuyup onaylamak, seçip çalıştırmak. |
| **Sonuçlar** | Çalıştırmalar · Bilinen hatalar | Projenin bütün çalıştırmaları; incelenip işaretlenmiş hatalar. |
| **Kalite** | Sürüm kararı · Test setleri · Kalite eşiği | Yeni bir sunucu sürümü öncekinden kötü mü, canlıya çıkabilir mi? |
| **Ayarlar** | Genel · Gizli değerler | Proje adı, modeller, üyeler, çalıştırma sınırları, projeyi silme; token ve şifreler. |

Özet'ten Ayarlar'a kadar olanlar açık olan (ya da en son açtığınız) projeye aittir; proje adının olduğu kutudan başka
projeye geçilir. Yöneticiler altta bir de **Yönetim** bölümünü görür: **Kişiler** (Kullanıcılar · Ekipler), **Yapay zekâ
modelleri**, **Altyapı** (Worker'lar · Ağ kuralları) ve **Denetim kaydı**.

Seyrek gereken sayfalar menüde değildir; ilgili oldukları yerden açılır ve üstlerindeki bağlantıyla oraya dönülür:

| Sayfa | Nereden açılır |
|---|---|
| **Başlarken** (hazır örnek, kavramlar) | Sağ üstte adınızın altındaki menü |
| **Kapsam** (hangi araçların testi yok) | **Testler** sayfasının altındaki **Hangi araçların testi yok?** |
| **Araç listesi değişiklikleri** | **Sunucular**'da sunucunun kartındaki **Listede ne değişti?** |
| **Test seti çalıştır** | **Kalite → Test setleri**'nde bir seti açın, yayımlanmış sürümün **çalıştır** düğmesi |
| **Eğilimler** | Aynı sayfadaki **Sonuçları zaman içinde nasıl değişti?** |

Hepsine **Ctrl K** ile de gidilir. Eski adresler (yer imleri) yeni sayfalara yönlendirilir.

### Testler sayfası: en kısa yol

1. **Testler** sayfasını açın ve sunucuyu seçin. Sunucunun birden çok ortamı varsa ortam, projede yapay zekâ modeli
   varsa model de seçilir.
2. **Yapay zekâyla test yaz**'a basın ve **Ne yazılsın?** sorusunda türü seçin:
   - **Asistan testleri:** yapay zekâ modeli, bir kullanıcının soracağı soruları ve asistanın hangi aracı kullanması
     gerektiğini yazar. **Ne test edilmeli?** kutusuna isteğinizi yazın (ör. "Bir ürünün bir depodaki stoku sorulduğunda
     miktar dönmeli").
   - **Araç testleri:** platform, araçların parametrelerinden doğrudan çağrılar çıkarır (sınır değerler, hatalı girdiler).
     Model kullanılmaz.
   - **İkisi birden.**

   Düğme, ilerleme kutusu ve sonuç hangi türün yazıldığını söyler; bitince liste o türün sekmesini açar. Bunun için
   sunucuya bir kez bağlanılmış olmalıdır; sunucu eklenince bu kendiliğinden yapılır.
3. Testler iki sekmede listelenir: **Asistan testleri** (cümlelerinizden yazılanlar) ve **Araç testleri** (panonun
   araçların parametrelerinden ürettikleri). Bir testin satırındaki **Detay**'a basın: yanda açılan pencere testin ne
   yaptığını, kullanıcının cümlesini ve beklentilerini gösterir. Okuyun; doğruysa onaylayın (aşağıda "Onay"). Kimsenin
   onaylamadığı test çalışır ama "geçti" ya da "kaldı" demez.
4. Listeden testleri işaretleyip **Çalıştır**'a basın; çalıştırmanın sayfası açılır. Birden çok test işaretlediğinizde
   seçtikleriniz listenin üstünde türlerine göre gruplanır; istemediğinizi oradan çıkarırsınız. Tek bir testi kendi
   sayfasından ya da **Detay** penceresinden de çalıştırabilirsiniz. Sunucu ayakta değilse testler çalıştırılamaz ve
   sayfa bunu kırmızıyla söyler. Bütün çalıştırmalar **Sonuçlar**
   sayfasındadır.
   **Pano başlatmadan önce sorar:** seçtiğiniz testlerden bazıları sonuç vermeyecekse (henüz onaylanmamış bir taslak,
   ya da çağırdığı araç bu ortamda *engelle* durumunda) pano kaç testin neden sonuç vermeyeceğini, hangileri olduğunu
   ve ne yapmanız gerektiğini yazar. **Vazgeç** ile düzeltirsiniz, **Yine de çalıştır** ile denemeye devam edersiniz.
   Aynı soru bir test setini çalıştırırken de sorulur (60 testten büyük setlerde sorulmaz).

Listede en son yazılan ya da değiştirilen test en üsttedir; bir sütun başlığına basınca o sütuna göre sıralanır.

**Testi silmek:** testin satırındaki çöp kutusuna (ya da testin sayfasındaki **Sil**'e) basın; pano önce sorar. Test
bütün sürümleri ve onaylarıyla silinir, kayıtlı seçimlerden ve henüz yayımlanmamış test setlerinden de çıkar. Daha önce
yapılmış çalıştırmaların sonuçları kalır, denetim kaydında testin silindiği yazar. Yayımlanmış bir test setindeki test
silinmez; önce o seti silin. Silmek için QA Lead ya da proje sahibi rolü gerekir.

Sayfanın üstündeki **Elle yaz** bir testi üç soruyla kendiniz yazmanızı sağlar. Arama kutusu testin başlığında,
anahtarında, türünde, etiketlerinde ve yazarında arar.

**Kayıtlı seçim.** Aynı testleri sık çalıştırıyorsanız işaretleyip **Bu seçimi kaydet**'e basın ve bir ad verin
(örneğin "hızlı kontrol"). Sonra **Kayıtlı seçimler** listesinden adına basınca aynı testler yeniden işaretlenir.
Taslaklar da girebilir. Komut satırında aynı seçim `--suite` ile çalıştırılır.

**Onay.** Onayın iki biçimi vardır; hangisinin geçerli olduğunu kurulum belirler:

- **Tek adım** (tek bilgisayar kurulumu; tek kişinin kullandığı kurulumlar): beklentilerin yanındaki **Onayla**
  düğmesi beklentileri sayılır yapar ve testi onaylar. Yalnızca bazı beklentiler doğruysa onları tek tek onaylayın.
  İkinci bir kişinin de bakmasını isterseniz testin sayfasındaki **Gözden geçirmeye gönder** durur; zorunlu değildir.
- **İki kişi** (ekibin ortak kullandığı kurulumlar, varsayılan): yazan kişi beklentileri **Tümünü onayla** ile onaylar;
  bu, testin sonuç vermesine yeter. Testin sürüm kararında sayılması için **Gözden geçirmeye gönder** ile ikinci bir
  kişiye yollanır; o kişi onaylar.

**İki tür test vardır:**

| Tür | Ne yapar | Model gerekir mi? |
|---|---|---|
| **Araç testi** | Sunucunun bir aracını belirli değerlerle doğrudan çağırır ve cevabı kontrol eder (ör. yanlış bir değerin reddedilmesi, sınır değerler). Platform bunları araçların parametrelerinden kendisi türetir. | Hayır. Sonuçlarda "model kullanılmadı (araç testi)" yazar. |
| **Asistan testi** | Bir kullanıcı cümlesini modele verir; modelin doğru aracı doğru değerlerle çağırıp çağırmadığını ve cevabını ölçer. Bunları yapay zekâ modeli sizin cümlelerinizden yazar. | Evet. Seçtiğiniz modelle çalışır. |

**Sonuçları okurken bilmeniz gerekenler:**

- **"Değerlendirilmedi"** yazan bir test çalışmıştır ama sonucu sayılmamıştır. En sık nedeni: yapay zekânın yazdığı
  beklentiler henüz onaylanmamıştır. Testin ayrıntısında hangi beklentinin tuttuğunu görürsünüz; doğru olanları
  onaylayıp yeniden çalıştırınca "geçti" ya da "kaldı" sonucu çıkar. Onaylanmamış bir test hiçbir zaman "geçti" sayılmaz.
- **"Araç kuralı engelledi"** yazan bir testte çağrı sunucuya hiç gitmemiştir: araç o ortamda testler için engellidir.
  Sunucular sayfasında aracın **Testlerde** ayarını "izin ver" yapın. Testler sayfası, engelli araçlar varsa bunu
  çalıştırmadan önce de söyler.
- Araç testleri yalnızca bir kişinin **salt okunur** olarak sınıflandırdığı araçlar için üretilir; veri değiştiren ya da
  henüz sınıflandırılmamış bir araç test değerleriyle doğrudan çağrılmaz.
- Yapay zekâ, kullanıcı cümlesinde geçmeyen bir değeri (ör. kimsenin söylemediği bir tarih, "İstanbul deposu" için "IST")
  beklenti olarak yazarsa bu beklenti **bilgi amaçlı** kalır; onaylasanız bile testin sonucunu belirlemez.
- Sunucu bir aracın parametrelerini değiştirirse o araç için verdiğiniz karar sıfırlanır ve yeniden onayınızı bekler.

Testler yazılınca sayfa kaçının asistan testi, kaçının araç testi olduğunu söyler. Zaten var olan araç
testleri yeniden eklenmez. Model kullanılabilir bir asistan testi yazamadıysa sayfa nedenini de yazar (ör. "sunucuda
olmayan araç adları kullandı"); bu durumda yeniden deneyin, isteğinizde araçların adını geçirin ya da daha güçlü bir
model seçin. Bilgisayarınızda çalışan yerel bir model (Ollama) çok araçlı bir sunucunun uzun isteğini okurken birkaç
dakika sürebilir.

Projede yapay zekâ modeli yoksa sayfa bunu söyler ve yalnızca parametrelerden basit testler yazılabilir. Modeli bir
platform yöneticisi **Yönetim → Yapay zekâ modelleri** sayfasındaki **Yapay zekâ modeli ekle** formuyla
ekler: servisin adresi, modelin adı, servis istiyorsa token'ı (şifrelenerek saklanır ve sonradan okunamaz) ve modelin
ekleneceği proje. Pano gerisini kendisi yapar: worker'ların servise erişmesine izin verir, servisi kaydeder, modele
izin verir ve modeli projeye ekler. Model artık Testler sayfasında seçilebilir. *Servis* modelin çalıştığı yerdir
(adres ve token), *model* o servisteki bir modelin adıdır; aynı servisteki ikinci bir model için form aynı adresle
yeniden doldurulur. Başka bir projeye eklemek için proje sahibi **Ayarlar → Yapay zekâ modelleri** bölümünü de
kullanabilir.

Aynı sayfadaki **Servisler ve modelleri** listesinde her servis bir kez, adresi, token'ı ve modelleriyle birlikte
görünür. Hem servisin hem her modelin yanında iki düğme vardır:

- **Devre dışı bırak / Etkinleştir:** devre dışı bir servis ya da model projelerde seçilemez ve çalıştırılamaz, ama
  bütün ayarlarıyla durur ve tek tıkla yeniden etkinleştirilir. Bir servisi devre dışı bırakmak onun bütün modellerini
  durdurur.
- **Sil:** pano önce sorar. Bir servis silinince modelleri ve kayıtlı token'ı da silinir (başka bir servis aynı
  token'ı kullanmıyorsa). Silinen bir şey listelerden kalkar ve aynı adla yeniden eklenebilir. Geçmiş test sonuçları
  olduğu gibi kalır ve hangi modelle çalıştıklarını göstermeye devam eder. Bu modeli kullanan projeler onu artık
  çalıştıramaz; aynı model **Yapay zekâ modeli ekle** formuyla yeniden eklenince projedeki ayar yeni modele geçer.

**Araçları sınıflandırırken yapay zekâdan öneri almak:** Sunucular sayfasında, bir ortamın araç listesinin üstündeki
**Araçların ne yaptığını yapay zekâya sor** düğmesine basın. Seçili model her aracın adını, açıklamasını ve parametrelerini okur; aracın ne
yaptığını (salt okunur, veri değiştirir, yan etki yaratır, veri siler) ve nedenini tek cümleyle önerir. Hiçbir aracı
çağırmaz. Sonuç araç listesinin üstündeki **Yapay zekânın araç incelemesi** kutusunda yazar: kaç araçta sizinle aynı
fikirde olduğu ve sizin kararınızdan farklı düşündüğü her araç, nedeniyle birlikte. Henüz karar verilmemiş araçlar için
öneriler araçların yanında "yapay zekâ önerisi: … — neden" olarak görünür. Her biri için **Öneriyi kullan**'a ya da hepsi için
**önerilerin hepsini kullan**'a basabilirsiniz; ama önce okuyun: yanlışlıkla "salt okunur" denen bir araç testte veri
değiştirebilir. Öneriyi kullanmak yalnızca aracın ne yaptığını kaydeder; testlerde ne olacağını (izin ver, taklit et,
engelle) yine siz seçersiniz. Sunucunun kendisi öneri veriyorsa ("sunucu önerisi: …") model olmadan da kullanılabilir.

**Bir iş uzun süre "bekliyor" görünürse:** testleri yazdırmak, sunucunun araçlarını getirmek ve sunucuya giriş hazırlığı bir *worker* tarafından
yapılır. Yaklaşık 20 saniye içinde hiçbir worker işi almazsa sayfa sarı bir uyarıyla **nedenini** söyler ve **Beklemeyi
bırak** düğmesini gösterir. Platform yöneticisi olarak göreceğiniz nedenler: çalışan hiçbir worker yok; bir worker
başlamış ama çalışamıyor (çoğunlukla iş kuyruğuna, RabbitMQ'ya giremiyor); iş, worker'ı olmayan bir havuzda bekliyor
(uyarı iki havuzun da adını verir; sunucunun bağlantısında **Worker havuzu** alanı düzeltilir); worker başka işlerle
meşgul; ya da worker çalışıyor ama iş ona ulaşmamış (Api kuyruğa ulaşamıyor). Worker'ları görme yetkisi olmayan bir
üye genel bir uyarı görür ve platform yöneticisine sorar (Yönetim → Altyapı → Worker'lar).

**İki kişi kuralı:** açık olduğu kurulumlarda bir testi yazan ya da en son düzenleyen kişi (beklentileri onaylamak da
düzenleme sayılır) o testi kendisi onaylayamaz; onayı, onay yetkisi olan başka biri verir. Sayfa bunu gözden geçirme
ekranında önceden söyler. Kural bir kurulum ayarıdır (`Sentinel__Scenarios__FourEyes`): ekibin ortak kullandığı
kurulumlarda açıktır; tek bilgisayar kurulumunda kapalı gelir, çünkü orada ikinci bir kişi yoktur. Kapalıyken de kimin
yazdığı ve kimin onayladığı denetim kaydına yazılır. İkinci kişi **Yönetim → Kişiler → Kullanıcılar → Yeni kullanıcı** ile
eklenir ve projeye **Ayarlar → Üyeler**'den alınır.

## 4. İlk kez: hazır örneği çalıştırın

Sağ üstte adınızın altındaki menüde **Başlarken**'i açın. **Örneği kur ve çalıştır** düğmesi (platform yöneticisi
yetkisi gerekir) sırasıyla bir ekip, bir proje,
örnek bir stok MCP sunucusu, bir ağ kuralı ve bir test oluşturur, sonra testi çalıştırır. Her adım ekranda
açıklanır. Sonunda "sonucu aç" bağlantısıyla geçen bir testin nasıl göründüğünü görürsünüz.

Örnek, kurulumla birlikte gelen örnek sunucuya bağlanır. **Tek bilgisayar paketinde** ve **geliştirme kurulumunda**
(Docker) bu sunucu vardır ve örnek çalışır. **Şirket kurulumunda** örnek sunucu yoktur: Başlarken sayfası bunu söyler
ve düğmeyi göstermez; orada doğrudan 5. bölüme geçin.

## 5. Kendi sunucunuzu test etmek: adım adım

Bu bölüm her kurulumda aynıdır. Her adımın başında onu **kimin** yaptığı yazar; tek bilgisayar kurulumunda hepsini
`admin` olarak siz yaparsınız. Aynı yolun, her adımda ne görmeniz gerektiğiyle birlikte daha ayrıntılı anlatımı:
[Tek bilgisayara kurulum ve ilk test](TEK-BILGISAYAR.md), B ve C bölümleri.

### Adım 1 — Proje oluşturun (platform yöneticisi)
**Ana sayfa → Yeni proje.** Bir ad yazıp **Oluştur ve sunucu ekle**'ye basın; gerisi kendiliğinden doldurulur ve
**Sunucular** sayfası açılır. **Diğer ayarlar** kapalı gelir; şunlar gerekiyorsa açın: anahtar, ekip, **veri sınıfı**
(testlerde görülecek verinin ne kadar hassas olduğu; hangi yapay zekâ modellerinin bu veriyi görebileceğini belirler) ve
ortamlar (örneğin `dev, test`). Canlıya benzer ortamları **Üretim benzeri ortamlar** alanına ayrıca yazın; orada
kurallar daha sıkıdır: yalnızca salt okunur olduğu onaylanmış araçlar çalışır.

Projeyi oluşturan kişi otomatik olarak **proje sahibi** olur. Başkalarını **Ayarlar → Üyeler** bölümünden ekleyin.
Kişiler listede ancak platforma en az bir kez giriş yaptıktan sonra görünür.

### Adım 2 — Worker, yapay zekâ modeli ve ağ kuralı (platform yöneticisi)
Testleri worker'lar çalıştırır ve worker'lar yalnızca izin verilen adreslere bağlanabilir.

- **Yönetim → Altyapı → Worker'lar:** **Havuzlar** tablosunda sunucunuza erişebilen havuzun **Canlı worker'lar** sütununda en az
  1 yazmalı.
- **Yönetim → Yapay zekâ modelleri:** **Yapay zekâ modeli ekle** formunu doldurun: servisin adresi,
  modelin adı, servis istiyorsa token'ı ve modelin ekleneceği proje. Pano gerisini kendisi yapar ve dört adımı tek
  tek "tamam" diye yazar: worker'ların servise erişmesine izin verir, servisi kaydeder, modele izin verir, modeli
  projeye ekler. *Servis* modelin çalıştığı yerdir (adres ve token); *model* o servisteki bir modelin adıdır.
- **MCP sunucunuzun adresi:** önceden bir şey yapmanız gerekmez. Sunucuyu ağ kurallarını yönetebilen biri (platform
  yöneticisi) eklerse adresin ağ kuralı kendiliğinden yazılır; yalnızca o adrese ve porta izin verilir. Başka biri eklerse
  sayfa izin gerektiğini söyler; yöneticide aynı yerde **… adresine izin ver ve yeniden dene** düğmesi çıkar.
  Elle eklemek için: **Yönetim → Altyapı → Ağ kuralları → Yeni ağ kuralı**: **Amaç** "MCP sunucusu", **Adres** sunucunun
  makine adı (örneğin `mcp.sirketiniz.com`), **Portlar** `443`. Sunucu worker ile aynı bilgisayardaysa adres yerine
  **ya da adres aralığı** alanına `127.0.0.1/32` yazılır.

### Adım 3 — Sunucuyu ekleyin (geliştirici ya da proje sahibi)
**Sunucular → Sunucu ekle** (projenin ilk sunucusunda form açık gelir). Adını ve adresini yazın, giriş gerekiyorsa
seçin ve **Sunucuyu ekle ve bağlan**'a basın. Sunucu kaydedilir, bağlanılır ve araçları listelenir; ayrıca
bir düğmeye basmanız gerekmez.

**Sunucu ayakta mı?** Worker'lar her sunucuya yarım dakikada bir küçük bir istek gönderir (giriş bilgisi göndermez,
araç çağırmaz). Yanıt vermeyen sunucu, kartında, Testler sayfasında ve Genel bakışta kırmızı görünür: ne zamandan beri ve
neden bağlanılamadığı yazar. Bu sırada testleri çalıştırılamaz; sunucu yanıt verince kendiliğinden açılır.

- **Ad:** okunur bir ad (örneğin "Sipariş arama").
- **URL:** sunucunun MCP adresi (örneğin `https://mcp.sirketiniz.com/mcp`).
- **Kimlik doğrulama:**
  - *Kimlik doğrulama yok* — açık sunucular için.
  - *Bearer token* — `Authorization: Bearer …` başlığıyla gönderilir. Token'ı aynı formda yeni bir gizli değer olarak
    yapıştırabilir ya da kayıtlı bir gizli değeri seçebilirsiniz.
  - *Başlıkta değer* — örneğin `X-Api-Key` başlığında bir anahtar. **Başlık adı**'na başlığın adını yazın, token'ı
    aynı formda girin.
  - *OAuth girişi* — sunucu bir kişinin giriş yapmasını istiyorsa:
    1. *OAuth girişi*ni seçin. Sunucu kapsam istiyorsa kapsamları yazın, sonra kaydedin.
    2. Ortamın altında **Sunucuya giriş yap** düğmesine basın. Tarayıcınız sunucunun kendi giriş sayfasına gider.
    3. Orada giriş yapıp izin verin. Tarayıcı MCP TestLab'a döner ve giriş birkaç saniyede tamamlanır.
    4. Bundan sonra ortamda "Giriş yapıldı" yazar. Bu ortamın tüm testleri bu girişi kullanır.

    Komut yazmanız, bir şey kopyalamanız ya da gizli değer seçmeniz gerekmez. Giriş, `OAUTH_<SUNUCU>_<ORTAM>` adlı
    gizli değerde saklanır ve ortama kendiliğinden bağlanır. MCP TestLab şifrenizi hiç görmez. Girişi yalnızca onu başlatan
    kişi tamamlayabilir.

    Araçlar getirilirken sunucu giriş istediğini söylerse, sayfa bu adımları hatırlatır. CI gibi
    tarayıcısız ortamlar için komut satırı yolu da durur: `sentinel auth login --url …` ve `sentinel auth export --url …`.
- **Diğer ayarlar** kapalı gelir ve çoğu zaman gerekmez: aktarım (eski bir sunucu için `legacy-sse`), veri sınıfı,
  kuralı olmayan araçlara ne olacağı ("engelle" kalsın) ve worker havuzu (birden çok havuz varsa sunucuya erişebilen
  havuz).

Bağlantıyı sonradan değiştirmek için sunucunun kartını açıp **Bağlantıyı düzenle**'ye basın. Gizli değerlerin tamamı
**Ayarlar → Gizli değerler** sekmesindedir: kaydedildikten sonra değeri kimse göremez; **Değeri değiştir** ile yenisi
yazılır.

Seçtiğiniz gizli değer, bağlantıyı kaydederken bu ortama kendiliğinden bağlanır ve **Bağlı gizli değerler** başlığının
altında görünür. Bağlı değilse sayfa sarı bir uyarıyla söyler; altındaki **… değerini bağla** düğmesi tek tıkla bağlar.

**Sunucuyu kaldırmak:** sunucu kartının sağ üstündeki **Sil** düğmesine basın. Pano önce sorar, sonra sunucuyu ona
dair her şeyle birlikte siler: bağlantıları, araç ayarları, getirilmiş araç listeleri, testleri, test setleri
ve kayıtlı seçimleri, çalıştırmaları ve sonuçları, sürüm kararları. Hiçbir sayfada izi kalmaz; denetim kaydında
yalnızca silindiği yazar. Test geçmişi olan bir sunucu da silinebilir; devam eden bir çalıştırması varsa önce o
bitmeli ya da iptal edilmelidir. Sunucunun adı yeniden kullanılabilir. Gizli değerlerin kendisi silinmez.

**Sunucunun araçlar dışında sundukları:** "Bağlan ve yenile" araçların yanında sunucunun yapay zekâ modeline
talimatını, desteklediğini söylediği yetenekleri, kaynaklarını (okunmak için sunduğu dosya ve veriler), kaynak şablonlarını
ve hazır komutlarını da listeler. Bunlar ortamın altındaki **Sunucunun araçlar dışında sundukları** bölümünde görünür.
Yalnızca listelenir: hiçbiri okunmaz ya da çalıştırılmaz. Sunucunun uzun listelerinden yalnızca ilk sayfa gösterilir.

### Adım 4 — Araçlara karar verin (geliştirici; izin vermek için proje sahibi)
Sunucu eklenince araçları açıklamaları ve parametreleriyle listelenir. Sunucuda araç değişirse kartındaki **Bağlan ve
yenile** sunucunun sunduğu her şeyi yeniden okur. Her araç için iki ayrı seçim vardır:

- **Ne yapar?** — aracın türü: salt okunur / veri değiştirir / yan etki yaratır / veri siler. *Yan etki yaratır*: bu
  sunucunun verisini değiştirmeden gerçek bir kişiye ya da başka bir sisteme ulaşan araçlar (SMS, e-posta ya da bildirim
  gönderen; ödeme, giriş ya da başka bir süreç başlatan). Testte gerçekten çağrılırlarsa o kişiye ulaşırlar; bu yüzden
  veri değiştiren araçlar gibi taklit edilmeleri ya da engellenmeleri iyi olur. Sunucunun kendi önerisi ya da
  **Araçların ne yaptığını yapay zekâya sor** ile alınan öneri aracın altında yazar; **Öneriyi kullan** ya da **… önerinin hepsini kullan**
  ile alınır.
- **Testlerde** — testler bu aracı gerçekten çağırsın mı (*izin ver*), sunucuya gitmeden hazır bir cevap mı dönsün
  (*taklit et*), hiç çağrılmasın mı (*engelle*).

Başlangıç için yalnızca salt okunur araçlara izin verin. Veri değiştiren araçları test ortamında ve bilerek açın.

**Dikkat: bir aracın ne yaptığını seçmek ona izin vermez.** Bir araca *salt okunur* demek **Testlerde** seçimini
değiştirmez; yeni gelen bir araç, ortamın kuralı olmayan araçlar ayarındaki eylemi alır (siz
değiştirmediyseniz *engelle*). Hepsi *engelle* kalırsa hiçbir çağrı sunucuya gitmez ve testler değerlendirilemez. Pano
bunu araç listesinin üstünde söyler: hiçbir araç çağrılmıyorsa ya da salt okunur dediğiniz araçlar hâlâ engelliyse
sarı bir uyarı çıkar. Altındaki **Salt okunur … araca testlerde izin ver** düğmesi, salt okunur olarak seçtiğiniz
araçların hepsine tek seferde izin verir; önce hangi araçlar olduğunu gösterip sorar. Veri değiştiren ya da silen
araçlara bu düğme dokunmaz: onlara tek tek siz karar verirsiniz.

#### Bir aracı denemek

Test yazmadan önce bir aracın ne döndürdüğünü görmek için araç adının altındaki **Dene** düğmesine basın:

1. Değerleri forma yazın. Form, aracın kendi parametrelerinden oluşur; liste ve nesne gibi değerler JSON olarak yazılır.
   Boş bırakılan alan gönderilmez.
2. **Aracı çağır**'a basın. Araç bir kez çağrılır; gönderilen değerler, cevap ya da hata ve süre aynı yerde görünür.
3. İsterseniz **Teste çevir** deyin, testin ne bekleyeceğini seçin ve taslağı kaydedin. Test aynı çağrıyı yeniden yapar.
   Kaydedilen test **Testler** sayfasında, o sunucunun **Araç testleri** sekmesindedir; **Listede göster** sizi oraya götürür.

**Testlerde** seçimi burada da geçerlidir: *engelle* ya da *taklit et* seçili bir araç çağrılmaz. Salt okunur olarak
işaretlenmemiş bir araçta pano önce gönderilecek değerleri gösterip sorar; veri değiştiren, veri silen ya da yan etki
yaratan araçlar için ayrıca değiştiren araçları çalıştırma yetkisi gerekir (proje sahibinde vardır).

Deneme bir test sonucu değildir: Sonuçlar listesinde görünmez, başarı oranını, kalite eşiğini ve sürüm kararını
etkilemez. Denetim kaydında yer alır. Hassas görünen değerler sonuçlardaki gibi gizlenir. Düğmeyi, test çalıştırabilen ve
araçların cevaplarını okuyabilen kişiler görür: geliştirici, QA lideri ve proje sahibi.

### Adım 5 — Test yazın ve beklentilerini onaylayın (geliştirici ya da test uzmanı)
İki yol vardır; ikisi de aynı türden testler üretir.

**Yapay zekâya yazdırmak (en kısa yol):** **Testler** sayfasında sunucuyu seçin, **Yapay zekâyla test
yaz**'a basın, **Ne test edilmeli?** kutusuna isteğinizi kendi cümlelerinizle yazın, **Ne yazılsın?** altında test türünü seçin ve
alttaki düğmeye (ör. **Asistan testlerini yaz**) basın (ayrıntısı 3. bölümde, "Testler
sayfası: en kısa yol").

**Elle yazmak:** **Testler** sayfasının üstündeki **Elle yaz.** Sayfa üç soru sorar:

1. **Ne test ediliyor?** Sunucu ve testi sonradan bulmanızı sağlayacak bir başlık.
2. **Kullanıcı ne diyor?** Kullanıcının asistana yazdığı metin.
3. **Asistan ne yapmalı?** Ya *bir araç kullanmalı* (aracı listeden seçin; seçtiğiniz araç açıklamasıyla altında
   belirir, önemli olan değerleri doldurun) ya da *hiçbir araç kullanmadan cevap vermeli*. İsterseniz cevapta
   geçmesi gereken bir sözcük ya da sayı da yazabilirsiniz.

Bu kadarı bir testi kaydetmeye yeter. **Diğer ayarlar (isteğe bağlı)** bölümü kapalı gelir; içinde asistanın
kullanmaması gereken araçlar, testin türü ve anahtarı, kabul kriterleri ve seçilen araçların bir ortamdaki durumu
vardır. Bir araç ya beklenir ya yasaklanır: birinde seçtiğiniz araç ötekinde sunulmaz. Sayfanın sonundaki önizleme,
testin ne yaptığını ve sonucunu neyin belirleyeceğini cümlelerle gösterir. **Taslak olarak kaydet** testi yalnızca sizin
denemeniz olarak kaydeder. Yanındaki düğme kurulumun kuralına göre değişir: tek adımda **Kaydet ve onayla**, iki kişide
**Kaydet ve gözden geçirmeye gönder**.

**Okumak ve onaylamak.** Yapay zekânın yazdığı ve panonun araçların parametrelerinden ürettiği taslakların
beklentileri, bir kişi okuyup onaylayana kadar sayılmaz: onaylanmamış test çalışır ama "geçti" ya da "kaldı" demez.
**Testler** sayfasında testin satırındaki **Detay**'a basın (ya da başlığına tıklayıp sayfasını açın); **Bu test ne
yapar?** özetini, kullanıcının cümlesini ve beklentileri okuyun. Doğruysa onaylayın: tek adımlı kurulumda **Onayla**,
iki kişili kurulumda **Tümünü onayla** (3. bölüm, "Onay"). Yanlış bir beklentiyi onaylamayın: onaylanmayan beklenti
sonucu belirlemez. Panoda bir taslağın beklentisi değiştirilemez; yanlış bekleyen bir testi **Elle yaz** ile
doğru beklentiyle yeniden yazın.

**Taslağın dili.** Yapay zekâ başlığı, kullanıcının sorusunu ve kabul ölçütünü panoyu kullandığınız dilde yazar:
pano Türkçeyse Türkçe, İngilizceyse İngilizce. Araç adları, parametre adları ve değerleri sunucudaki gibi kalır.
Önceden yazılmış taslaklar yazıldıkları dilde kalır.

**"Gözden geçirmeye gönder" ne demek?** Taslak yalnızca sizin denemenizdir: çalıştırabilir ve sonucunu görebilirsiniz,
ama sürüm kararında sayılmaz. Bu düğme testi ikinci bir kişiye yollar; o kişi **Testler**
sayfasının altındaki **Onay bekleyenler** bağlantısında görür, okuyup onaylar ya da değişiklik ister (testi yazan kişi kendi testini onaylayamaz). Onaylanan test bir test setine
eklenebilir. Beklentilerin hepsi onaylanmadan düğme çalışmaz ve sayfa nedenini yazar. Yalnızca test edip sonuç görmek
istiyorsanız bu düğmeye basmanız gerekmez; tek adımlı kurulumda **Onayla** zaten testi onaylar.

**Pano güncellendiyse.** Açık bıraktığınız bir sekme eski hâliyle çalışmaya devam eder; pano bunu fark edince sayfanın
üstünde "Pano güncellendi" uyarısı ve **Sayfayı yenile** düğmesi çıkar.

### Adım 6 — Testi çalıştırın (geliştirici ya da test uzmanı)
**Testler** sayfasındaki listede çalıştırmak istediğiniz testleri işaretleyin ve **Çalıştır (…)** düğmesine basın.
Seçtiğiniz testlerden bazıları sonuç vermeyecekse pano başlatmadan önce sorar ve nedenini yazar (3. bölüm). Çalıştırmanın
sayfası açılır ve sonuç geldikçe güncellenir.

Yayımlanmış bir test setini çalıştırmak için: **Kalite → Test setleri** (Adım 8).

### Adım 7 — Sonucu okuyun
Çalıştırma sayfası önce bir kişinin okuyacağı şeyleri gösterir:

- En üstte genel sonuç (**geçti / kaldı / hata**) ve tek cümlelik gerekçesi; bir şey sonuç vermediyse altında ne
  yapılacağını söyleyen bir uyarı.
- İki sayı: başarı oranı (kaç testin geçtiği, kaldığı ve hata verdiğiyle) ve süre. Çalışırken ilerleme de görünür.
- **Bu çalıştırmanın testleri:** her test için bir satır: başlığı, sonucu ve gerekçesi. Bir satırı açınca modele ne
  sorulduğunu, modelin hangi aracı hangi değerlerle çağırdığını, sunucunun cevabını ve her beklentinin sonucunu
  sırayla görürsünüz.
  Asistan testleri ve araç testleri ayrı başlıklar altındadır.
- Kalite eşiği tanımlıysa eşiğin kararı ve kuralları.

**Sonucu e-postayla göndermek:** çalıştırma bitince sayfanın üstündeki **E-posta ile gönder**'e basın. Bilgisayarınızın
varsayılan e-posta programı (ör. Outlook) sonucu yazılmış yeni bir iletiyle açılır; alıcıyı siz seçer, siz gönderirsiniz.
Uzun sonuçlarda önce geçmeyenler yazılır, sığmayanların sayısı belirtilir; tamamı için **CSV indir**'i kullanıp ekleyin.

Sayfanın sonundaki **Ayrıntılar ve ölçümler** kapalı gelir; açınca şunlar görünür: **Test sonuçları** (her testin
kaç denemesinin geçtiği ve başarı oranının güven aralığı), **Ölçümler** (araç seçimi ve argüman doğruluğu, gecikmeler,
token'lar), model uyumluluğu, **Gerileme** (referans ya da seçtiğiniz başka bir çalıştırmayla karşılaştırma), **Kabul
kriterleri**, nedenine göre hatalar, çalıştırmanın kimlikleri, referans yapma ve yasal saklama.

Kalan bir testi çalıştırmanın sayfasında nedenine göre işaretleyin: sunucu hatası, düzeltilecek test, bilinen sorun.
İşaretlenenler **Sonuçlar → Bilinen hatalar** sekmesinde, çalıştırmaların tamamı **Sonuçlar → Çalıştırmalar**
sekmesindedir.

### Adım 8 — Test seti oluşturun ve sürüm kararı verin
Sürüm kararı dört parçadan oluşur; hepsi **Kalite** bölümündedir.

1. **Test seti.** **Test setleri** sekmesinde bir set oluşturun, onaylı testleri işaretleyip birlikte ekleyin (ya da
   **Kendim test yazayım** ile bu set için yeni bir test yazın) ve **yayımlayın**.
   Yayımlanan sürüm dondurulur; her yeni sunucu sürümü aynı testlerle ölçülür.
2. **Kalite eşiği.** **Kalite eşiği** sekmesinde kuralları seçin: örneğin "geçen testlerin oranı en az %95",
   "değerlendirilemeyen test olmasın", "referans çalıştırmada geçen hiçbir test kalmasın". Eşiği **projenin varsayılanı**
   yapın ya da test setinin sayfasında o set için seçin. Eşiği olmayan bir çalıştırma için geçti ya da kaldı kararı
   verilmez. Kuralları sonradan değiştirdiğinizde eşiğin yeni bir sürümü oluşur; önceki çalıştırmaların kararı değişmez.
3. **Çalıştırma.** Test setinin sayfasında yayımlanan sürümü çalıştırın; açılan sayfada ortamı seçin, **Sunucu sürümü** alanına test ettiğiniz
   sürümün adını yazın (örneğin `2.4.0`) ve başlatın. Sürüm kararı sekmesi çalıştırmaları bu ada göre toplar; ad
   yazılmayan çalıştırma hiçbir sürüme sayılmaz. Komut satırında aynı iş `--server-version` ile yapılır.
4. **Referans çalıştırma.** İyi bildiğiniz bir çalıştırmanın sayfasındaki **Referans yap** düğmesiyle onu test setinin
   referansı yapın. Sonraki çalıştırmalar bununla karşılaştırılır; "yeni hata" kuralı ancak bir referans varken karar
   verebilir. Test setinin sayfası şu anki ve önceki referansları listeler.

Bir sunucu sürümünü canlıya çıkarmadan önce **Sürüm kararı** sekmesi kalite eşiğinin sonucunu, önceki sürümle farkları
ve açık sorunları bir arada gösterir. QA lideri buradan kararını kayda geçirir; karar sonradan değiştirilemez, yalnızca
yenisi eklenebilir.

**Kayıtlı seçimin test setinden farkı ne?** Kayıtlı seçim (Testler sayfası), birlikte çalıştırmak istediğiniz testlerin
serbest listesidir: taslaklar da girebilir, onay gerekmez, deneme içindir. Test seti ise yalnızca
onaylı testlerden oluşur ve yayımlanınca değişmez; sürüm kararı ona dayanır. Bir seçimin çalıştırması, ancak içindeki
bütün testler onaylıysa sürüm kanıtı sayılır.

**Ekibe kişi eklemek (yönetici).** **Yönetim → Kişiler → Ekipler** sekmesinde ekibin satırındaki **Üyeler** düğmesi ekibin
üyelerini açar; buradan kişi eklenir, ekipteki rolü seçilir ya da kişi çıkarılır. Kimlik sağlayıcıdaki bir gruba
eşlenmiş ekibin üyeleri o gruptan gelir ve buradan değiştirilmez.

## 6. CLI ve VS Code ile çalışmak

Geliştiriciler senaryoları YAML dosyası olarak kendi bilgisayarlarında yazıp çalıştırabilir:

```bash
sentinel validate scenarios/           # dosyaları kontrol et
sentinel discover --server siparis     # sunucunun araçlarını ve uyumluluğunu gör
sentinel run scenarios/ --report html:rapor.html
```

Merkezi platformda çalıştırmak için kişisel bir API token'ı gerekir. Sağ üstte adınıza tıklayıp **Hesabım** sayfasından
oluşturun; sayfa kopyalayıp kullanacağınız komutları da gösterir. Kendi bilgisayarınızda bir kez giriş yaparsınız
(komut token'ı sorar; yazdığınız ekranda görünmez), sonra çalıştırırsınız:

```bash
sentinel login --platform https://sentinel.sirket.internal
sentinel run scenarios/ --remote --wait
```

Pipeline'larda giriş yapılmaz: token `SENTINEL_TOKEN`, adres `SENTINEL_URL` gizli değişkeniyle verilir. VS Code
eklentisi de aynı girişi kullanır; isterseniz token'ı eklentinin kendi komutuyla ("Set Platform Token") da verebilirsiniz.

Adım adım anlatım (kurulum, proje dosyası, test üretme, yerel ve merkezi çalıştırma, regresyon, rapor, CI/CD, hata
durumları): [CLI Hızlı Başlangıç](CLI-QUICKSTART.md). `sentinel` komutunu parametresiz yazarsanız kısa bir başlangıç
özeti, `sentinel <komut> --help` yazarsanız o komutun örnekleri görünür.

VS Code eklentisi aynı dosyaları editörde doğrular ve senaryonun üstündeki "Run" bağlantısıyla çalıştırır.

**Eklentiyi kurmak:** eklenti bir VSIX dosyasıdır ve kendi CLI'ını içinde taşır; bilgisayarda .NET kurulu olması
gerekmez. Dosya işletim sistemine göre ayrıdır (Mac M serisi için `darwin-arm64`, Windows için `win32-x64` gibi).

1. Dosyayı üretin (bir kez, depo kökünde): `npm run package -w mcp-sentinel-vscode` (başka bir sistem için sona
   `-- win32-x64` gibi hedefi ekleyin). Dosya `vscode-extension/` altına yazılır.
2. VS Code'da **Extensions** görünümü → sağ üstteki **…** → **Install from VSIX…** ile dosyayı seçin. Komut satırından:
   `code --install-extension mcp-sentinel-vscode-0.1.0-darwin-arm64.vsix`.
3. **Developer: Reload Window** ile pencereyi yenileyin. Bundan sonra açtığınız VS Code terminallerinde `sentinel`
   komutu da çalışır (eklenti kendi CLI'ını terminale ekler). Komutlar Komut Paleti'nde (Cmd/Ctrl+Shift+P) "MCP TestLab"
   adıyla görünür. Eklenti, içinde `sentinel.yaml` olan bir klasör açıldığında ya da bir YAML dosyası açıldığında
   çalışmaya başlar.
4. Yazarken şema denetimi ve otomatik tamamlama için Red Hat'in **YAML** eklentisini (`redhat.vscode-yaml`) de kurun.
   Bu eklenti isteğe bağlıdır; o olmadan da dosya her kaydedildiğinde motorun kendi denetimi çalışır.
5. Platformla çalışmak için **MCP TestLab: Set Platform Token** komutuyla Hesabım sayfasında oluşturduğunuz token'ı
   girin. Platform adresi `mcpSentinel.platformUrl` ayarına, ya da `SENTINEL_URL` ortam değişkenine yazılır.

## 7. CI pipeline'ına eklemek

Her yeni sunucu sürümünde testlerin otomatik çalışması için `deployment/ci` altındaki Azure DevOps ya da GitLab
şablonlarını kullanın. Projenin **CI token'ı** (Proje sahibi oluşturur) pipeline'ın gizli değişkenine konur. Kalite
eşiği geçilemezse pipeline durur.

## 8. Sık sorulanlar

**Bir aracı neden çağıramıyorum?** Kimse sınıflandırmadıysa ya da eylemi "engelle" ise çağrılmaz. Sunucular sayfasında
aracın eylemini kontrol edin.

**Bir aracın ne döndürdüğünü test yazmadan görebilir miyim?** Evet: Sunucular sayfasında aracın altındaki **Dene**.

**Sunucuya bağlanılamıyor.** Sunucunun kartı nedenini yazar. En sık neden ağ iznidir: yönetici aynı yerdeki **…
adresine izin ver ve yeniden dene** düğmesine basar. Worker'ın canlı olduğunu da kontrol edin.

**Yapay zekâ modeli gerekli mi?** Yalnızca asistan testleri, testleri yapay zekâya yazdırmak ve yapay zekâ hakem için gerekir.
Araçları doğrudan çağıran testler model olmadan çalışır.

**Adımı ve şifremi nasıl değiştiririm?** Kullanıcı adı ve şifreyle giriş yapıyorsanız sağ üstte adınıza tıklayın: ikisini de
**Hesabım** sayfasından değiştirin (giriş yaptığınız kullanıcı adı aynı kalır). Şifrenizi unuttuysanız bir yönetici **Yönetim → Kişiler → Kullanıcılar → Şifreyi sıfırla** ile size
geçici bir şifre verir. Şirket hesabıyla giriyorsanız ad ve şifre şirketin giriş sisteminde değişir.

**Bir test setini silebilir miyim?** Evet: **Kalite → Test setleri** listesinde satırın **Sil** düğmesi.
Set yayımlanmış sürümleri, karşılaştırma tabanı ve bu setle yapılmış çalıştırmalar ve sonuçlarıyla birlikte silinir;
testlerin kendisi kalır.

**Gizli değeri unuttum, görebilir miyim?** Hayır. Gizli değerler yalnızca yazılabilir. Aynı adla yeni bir değer
kaydedin; yeni bir sürüm oluşur.

**Bir projeyi silebilir miyim?** Evet: **Ayarlar → Projeyi sil**. Pano onay için projenin anahtarını yazmanızı ister.
Silinen proje sunucuları, testleri, sonuçları, model ayarları, kalite eşikleri, gizli değerleri ve token'larıyla
birlikte silinir; denetim kaydında yalnızca silindiği yazar. Adı yeniden kullanılabilir; projesi kalmayan ekip de silinebilir. Devam eden
çalıştırmalar varsa önce iptal edilmelidir.
