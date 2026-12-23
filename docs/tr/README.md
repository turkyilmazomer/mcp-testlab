# MCP TestLab — Belgeler

> Ürünün adı 23 Aralık 2026'ya kadar **MCP Sentinel** idi. Komut (`sentinel`), ayar adları, veritabanı ve test dosyalarındaki
> `sentinel/v1` aynı kaldı; kurulu bir şeyi değiştirmeniz gerekmez.

Buradan başlayın: hangi belgenin ne için olduğu ve ilk kez nereden okunacağı aşağıdadır.

## Hangi belge ne için

| Ne yapmak istiyorsunuz | Belge |
|---|---|
| Ürünü **kendi bilgisayarıma** kurup ilk testimi çalıştırmak | [Tek bilgisayara kurulum ve ilk test: adım adım](TEK-BILGISAYAR.md) |
| Ürünü **şirketin sunucularına**, ekibin ortak kullanımı için kurmak | [Kurulum Rehberi](KURULUM.md) |
| Kurulmuş bir panoyu **kullanmak**: sunucu bağlamak, test yazmak, sonuç okumak, sürüm kararı vermek | [Kullanım Rehberi](KULLANIM.md) |
| Testleri **komut satırından** ya da CI'dan çalıştırmak | [CLI Hızlı Başlangıç](CLI-QUICKSTART.md) |
| CLI'ı şirket içi NuGet aynasıyla **kaynaktan derlemek** | [CLI bağımlılıkları](CLI-BAGIMLILIKLAR.md) |
| Kısa ömürlü token isteyen bir sunucu için **örnek proje** görmek | [Kütüphane örnek projesi](../../samples/scenarios-library/README.md) |
| Bilmediğim bir **sözcüğe** bakmak | [Terimler Sözlüğü](SOZLUK.md) |

İlk kez okuyorsanız sıra: önce kurulumunuza uyan kurulum belgesi, sonra Kullanım Rehberi'nin 5. bölümü ("Kendi
sunucunuzu test etmek: adım adım"). Tek bilgisayar kılavuzu bu ikisini tek belgede, sırayla verir.

## Tek ürün, üç kurulum biçimi

MCP TestLab üç biçimde kurulabilir. **Üçünde de çalışan program aynıdır:** aynı pano, aynı Api, aynı worker, aynı
veritabanı şeması. Bir kurulumda öğrendiğiniz her ekran ve her adım ötekinde de aynıdır; Kullanım Rehberi üçü için de
geçerlidir. Değişen yalnızca programın çevresidir: nasıl başlatıldığı, kimin nereden eriştiği, kimin nasıl giriş
yaptığı.

### Aynı olanlar

- Panonun bütün sayfaları ve menüleri: Ana sayfa, Özet, Sunucular, Testler, Sonuçlar, Kalite, Ayarlar, Yönetim.
- Bir sunucuyu bağlamak, keşif, araçlara karar vermek, test yazdırmak ve yazmak, beklentileri onaylamak, çalıştırmak.
- Sonuçların hesaplanması: aynı test, aynı sunucu ve aynı modelle her kurulumda aynı kurallarla değerlendirilir.
- Güvenlik kuralları: gizli değerler şifrelenir ve geri okunamaz; worker yalnızca ağ kurallarının izin verdiği
  adreslere bağlanır; yeni keşfedilen araçlar engelli gelir; onaylanmamış test sonuç vermez; her değişiklik denetim
  kaydına yazılır.
- Komut satırı aracı (`sentinel`) ve VS Code eklentisi: hangi kurulumun adresini verirseniz ona bağlanır.

### Farklı olanlar

| | **Tek bilgisayar** (paket) | **Geliştirme denemesi** (Docker) | **Şirket kurulumu** (sunucu) |
|---|---|---|---|
| Kimin için | Bir kişi: kendi bilgisayarında denemek ve çalışmak | Ürünü hızlıca denemek ya da geliştirmek | Bir ekibin ortak ve kalıcı kullanımı |
| Pano adresi | `https://localhost:8443`: yalnızca o bilgisayardan açılır | `https://localhost:18443`: yalnızca o bilgisayardan açılır | Şirketin verdiği adres: ağdaki herkes tarayıcıdan açar |
| Giriş | Ürünün kendi hesapları. İlk hesap `admin`; başka kişiler **Yönetim → Kişiler → Kullanıcılar**'dan eklenir | Deneme giriş sistemi (`alice`, `bob`) ve ürünün kendi hesapları | Şirket hesabı (OIDC), ürünün kendi hesapları ya da ikisi birden |
| Onay | Tek adım: testi yazan kişi okuyup onaylar. İkinci kişi istenirse ayarla açılır | Tek adım. İki kişilik kuralı denemek için `.env` dosyasına `FOUR_EYES=true` | İki kişi (varsayılan): yazan kişi onaylayamaz; kurulum ayarıyla kapatılabilir |
| Worker | Bir tane, aynı bilgisayarda, havuzu `local`; pano ile birlikte başlar | Bir tane, havuzu `dev` | İstenen sayıda; her ağ bölgesi için ayrı havuz |
| SQL Server ve RabbitMQ | Var olanlar kullanılır | Docker içinde birlikte gelir | Şirketin SQL Server'ı ve RabbitMQ'su |
| Nasıl çalışır | Bir pencerede `start`; pencere kapanınca durur | `docker compose up`; Docker çalıştıkça | Servis olarak, kesintisiz (Kubernetes ya da Docker) |
| HTTPS sertifikası | .NET'in geliştirme sertifikası: yalnızca o bilgisayarda geçerli | Kurulumun ürettiği deneme sertifikası | Şirketin sertifika otoritesinden |
| Veritabanı hesabı | Kurulumda verdiğiniz tek hesap her işi yapar | Şema ve uygulama için ayrı hesaplar | Şema ve uygulama için ayrı hesaplar; Api yalnızca veri okur ve yazar |
| "Başlarken" sayfasındaki hazır örnek | Çalışır: örnek sunucu pakette gelir ve pano ile birlikte başlar | Çalışır: örnek sunucu Docker içinde gelir | Örnek sunucu gelmez; sayfa bunu söyler ve kendi sunucunuzun adımlarını gösterir |
| Yeni sürüme geçiş | Yeni ZIP'i açıp `setup` | `git pull`, sonra `docker compose up --build` | Yeni imajlar; şemayı migrator günceller |
| Kurulum belgesi | [TEK-BILGISAYAR.md](TEK-BILGISAYAR.md) | [KURULUM.md](KURULUM.md) 2. bölüm | [KURULUM.md](KURULUM.md) 3–6. bölümler |

### Bu farkların kullanırken anlamı

- **Tek bilgisayarda tek başınızasınız, ve kurulum buna göredir.** Testi okuyup onaylamak tek adımdır; ikinci bir
  kişi aranmaz. Ekibin ortak kullandığı kurulumlarda kural tersidir: testi yazan kişi onu onaylayamaz, ikinci bir kişi
  onaylar. Bu bir kurulum ayarıdır (`Sentinel__Scenarios__FourEyes`); kimin yazıp kimin onayladığı her durumda denetim
  kaydına yazılır.
- **Tek bilgisayardaki pano başkasına bağlantı olarak gönderilemez.** Adresi `localhost`'tur; başka bilgisayardan
  açılmaz.
- **Tek bilgisayarda pencere kapanınca testler de durur.** Uzun süren çalıştırmalar ve CI'dan başlatılan testler için
  şirket kurulumu gerekir.
- **Kurulumlar arasında veri kendiliğinden taşınmaz.** Her kurulumun kendi veritabanı vardır. Dosya olarak (YAML)
  yazılan testler her kurulumda çalıştırılabilir ([CLI Hızlı Başlangıç](CLI-QUICKSTART.md)); panoda yazılmış testlerin
  bir kurulumun veritabanından ötekine taşınması denenmedi.

## Belgelerin durumu

Bu belgelerdeki ekran ve düğme adları panonun Türkçe arayüzündeki adlardır. Tek bilgisayar kılavuzu, paketten yapılan
sıfır bir kurulumda adım adım izlenerek denendi (macOS, 20 Aralık 2026); Windows'ta paketin kurulumu, başlatılması,
girişi ve bir sunucunun keşfi çalıştırıldı, kılavuzun tamamı orada henüz baştan sona izlenmedi. Tasarım ve mimari belgeleri İngilizcedir ve
bir üst klasördedir (`docs/`).
