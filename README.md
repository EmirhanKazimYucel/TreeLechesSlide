# 2D Platform Oyunları İçin Yapay Zekâ Destekli Otonom Playtester ve Analiz Aracı

![Unity](https://img.shields.io/badge/Unity-6000.3.11f1-000000?logo=unity&logoColor=white)
![ML-Agents](https://img.shields.io/badge/ML--Agents-4.2.0%20%2F%201.1.0-1f6feb)
![Inference Engine](https://img.shields.io/badge/Unity%20Inference%20Engine-2.6.1-0969da)
![PyTorch](https://img.shields.io/badge/PyTorch-2.2.2%20(CPU)-ee4c2c?logo=pytorch&logoColor=white)
![Course](https://img.shields.io/badge/SA%C3%9C%20BSM%20401-Tasar%C4%B1m%20Projesi-2da44e)

Unity Editor içinde çalışan, mevcut 2D platform oyunlarına **kod değişikliği gerektirmeden** entegre olan, **analitik kinematik zarf doğrulaması** ile **Derin Pekiştirmeli Öğrenme (PPO)** tabanlı otonom test ajanlarını birleştiren hibrit seviye doğrulama, 2D ısı haritası (heatmap) ve otomatik onarım (Auto-Fix) aracıdır.

---

## İçindekiler

- [Problem ve Hibrit Yaklaşım](#problem-ve-hibrit-yaklaşım)
- [Öne Çıkan Özellikler](#öne-çıkan-özellikler)
- [Sistem Mimarisi](#sistem-mimarisi)
- [Klasör Yapısı](#klasör-yapısı)
- [Deneysel Bulgular](#deneysel-bulgular)
- [Kurulum ve Unity Editor Kullanımı](#kurulum-ve-unity-editor-kullanımı)
- [Komut Satırı (Batchmode) Deneyleri ve Birim Testleri](#komut-satırı-batchmode-deneyleri-ve-birim-testleri)
- [PPO Eğitimini Yeniden Çalıştırma](#ppo-eğitimini-yeniden-çalıştırma)
- [Bilinen Sınırlamalar ve Gelecek Çalışmalar](#bilinen-sınırlamalar-ve-gelecek-çalışmalar)
- [Ekip ve Akademik Bilgi](#ekip-ve-akademik-bilgi)

---

## Problem ve Hibrit Yaklaşım

2D platform oyunlarında tek bir platformun konumu ya da karakterin zıplama kuvveti/yerçekimi değiştirildiğinde, bölümün hâlâ geçilebilir olduğunu doğrulamak genellikle geliştiricinin parkuru baştan sona elle oynamasına (manuel QA) dayanır.

Yalnızca pekiştirmeli öğrenme (RL) kullanan sistemlerde ajan bir boşluğu geçemediğinde **"bölüm mü fiziksel olarak imkânsız, yoksa ajan mı yeterince iyi oynayamadı?"** sorusu belirsiz kalır. Yalnızca analitik formül kullanan araçlar ise diken yerleşimleri, dar zamanlama pencereleri ve duvar dönüşlerinin pratikte oynanabilirliğini ölçemez.

Bu proje iki bileşeni tek bir Unity Editor penceresinde birleştirir:

1. **Analitik Kinematik Analizör (`KinematicAnalyzer`):** Parabolik zıplama zarfını, Unity Box2D'nin ayrık zaman (yarı-örtük Euler) adımını ve hava kontrolü olmayan karakterlerin aşma (overshoot) kısıtını hesaba katarak *"Fizik olarak mümkün mü?"* sorusunu yanlış alarmsız yanıtlar.
2. **PPO Tabanlı Otonom Ajan (`PlaytesterAgent`):** Bölümü hızlandırılmış fizik simülasyonunda onlarca kez gerçekten oynayarak *"Pratikte baştan sona oynanabiliyor mu, nerede ölünüyor/takılınıyor?"* sorusunu 2D ısı haritası ve geçiş başarı oranlarıyla yanıtlar.
3. **Hibrit Hüküm ve Auto-Fix:** Analitik karar ile ampirik deneme sonuçları her geçiş için birleştirilir (`OK`, `HARD`, `CONFIRMED_IMPOSSIBLE`, `ANALYTIC_FALSE_POSITIVE`, `SUSPECT_BLOCKED`, `IMPOSSIBLE_NOT_VISITED`, `NOT_VISITED`). İmkânsız bulunan platformlar tek tıkla geri alınabilir (`Ctrl+Z`) biçimde geçilebilir konuma kaydırılır.

---

## Öne Çıkan Özellikler

- **Sıfır Kod Değişikliğiyle Evrensel Entegrasyon:** `UniversalPlayerAdapter` ve `UniversalSceneScanner`, C# Reflection ve `MonoScript` kaynak analiziyle mevcut oyuncunun hız, zıplama, yerçekimi, Coyote Time, jump-cut değerlerini ve iki kontrol şemasından hangisini kullandığını otomatik çıkarır:
  - **Standart platformer (W/A/S/D + zıplama):** Örnek test oyunu `Assets/WasdTestGame` (`WASD_TestLevel.unity`).
  - **Sadece zıplama (otomatik koşu / duvardan sekme):** Örnek oyun `TreeLechesSlide` (`Level1.unity`, `SampleScene.unity`).
- **Tilemap ve Sahne Tarama:** `CompositeCollider2D` / `TilemapCollider2D` içeren tek parça zeminler `0,35 m` adımlı `Physics2D.RaycastAll` segmentasyonuyla yürünebilir platform düğümlerine ayrılır; `LoadScene` çağıran ölüm/bitiş tetikleyicileri otonom test boyunca geçici olarak devre dışı bırakılır.
- **Box2D Ayrık Zamanlı Kinematik Zarf:** Etkin kalkış hızı $v_{0y}' = v_{0y} - g_{\mathrm{eff}}\Delta t / 2$ düzeltmesi, 28 noktalı tavan/duvar çarpışma taraması, BFS erişilebilirlik grafı ve `OVERSHOOT_NO_AIR_CONTROL` kontrolü.
- **57 Boyutlu Egosentrik RL Gözlemi:** Mutlak konum verilmez; tüm mesafeler zıplama menzili/yüksekliğiyle ölçeklenir, fizik parametreleri girdi olarak verilir ve tüm yatay gözlemler/eylemler karakterin ileri yönüne göre aynalanır (8 öz-durum + 3 fizik + 13 platform/menzil payı + 5 hedef/diken + 4 zemin sondası + 12 yönde 24 ışın).
- **Tek Pencereden Karar Destek ve 2D Isı Haritası:** `PlaytesterEditorWindow` üzerinden `1×–50×` hızda otonom test, SceneView üzerine canlı 2D hareket/ölüm ısı haritası çizimi, Auto-Fix ve JSON/PNG rapor dışa aktarımı.
- **Tekrarlanabilir Deney Altyapısı ve Birim Testleri:** `PlaytesterBatch` ile komut satırından (batchmode) tam otomatik değerlendirme, 3000 çiftlik bağımsız fizik motoru kâhini (`TransitionOracleExperiment`) ve 14 adet NUnit EditMode birim testi (`PlaytesterEditModeTests`).

---

## Sistem Mimarisi

```mermaid
flowchart LR
    A["1. Oyun Sahnesi (Unity 2D)\nPlayer betiği, Collider2D, Tilemap,\ndiken/bitiş veya eğitim arenaları"] -->|sahne verisi| B["2. Tarama & Hibrit Doğrulama (C#)\nUniversalSceneScanner + PlayerAdapter\nKinematicAnalyzer (ayrık zamanlı zarf)"]
    B -->|s_t 57B, r_t| C["3. Politika (ML-Agents)\nPlaytesterAgent (PPO ONNX / Burst)\nKural Tabanlı & Rastgele Baseline"]
    C -->|a_t| B
    B -->|olaylar x, y, t, tür| D["4. Telemetri (TelemetryLogger)\n0,5 m hareket/ölüm ızgaraları\nGeçiş istatistikleri, JSON + PNG"]
    D -->|ızgaralar + istatistik| E["5. Editör Arayüzü & Rapor\nSceneView 2D Isı Haritası\nHibrit Hüküm & Auto-Fix"]
    E -->|Auto-Fix / görsel geri bildirim| A
```

---

## Klasör Yapısı

```text
TreeLechesSlide/
├── Assets/
│   ├── Core/ & Entities/             # Orijinal TreeLechesSlide oyunu (sadece-zıplama / duvar sekmesi)
│   ├── WasdTestGame/                 # Bağımsız W/A/S/D test oyunu ve seviye kurucusu
│   ├── Scenes/
│   │   ├── Level1.unity              # TreeLechesSlide 8 platformlu zig-zag bölüm
│   │   ├── SampleScene.unity         # 7,10 m kasıtlı imkânsız boşluklu bölüm
│   │   ├── WASD_TestLevel.unity      # 7,00 m kasıtlı imkânsız boşluklu W/A/S/D demo sahnesi
│   │   ├── WASD_TestLevel_AutoFixed.unity # Auto-Fix ile onarılmış yedek sahne
│   │   └── PlaytesterTraining.unity  # 24 paralel arenalı ML-Agents eğitim sahnesi
│   ├── Playtester/Models/            # Eğitilmiş v3 ONNX modelleri (PlaytesterPlatformer & PlaytesterJumpOnly)
│   ├── Scripts/
│   │   ├── Core/                     # PlatformerPhysicsConfig, PlatformerController2D, UniversalPlayerAdapter, PlatformNode, HazardZone, PlaytesterLevelContext
│   │   ├── Environment/              # UniversalSceneScanner, CurriculumLevelGenerator, TrainingArena, TrainingBootstrap
│   │   ├── AI/                       # PlaytesterAgent (57B egosentrik), PlaytesterHeuristicPolicy
│   │   └── Analytics/                # KinematicAnalyzer, TelemetryLogger, PlaytesterEvaluationRunner, TransitionOracleExperiment
│   ├── Editor/                       # PlaytesterEditorWindow, PlaytesterSceneBuilder, PlaytesterBatch
│   └── Tests/Editor/                 # PlaytesterEditModeTests (14 NUnit EditMode testi)
├── config/
│   └── playtester_ppo.yaml           # ML-Agents PPO, ICM ve 4 kademeli müfredat yapılandırması
├── Docs/
│   └── PLAYTESTER_KULLANIM.md        # Ayrıntılı kullanım ve demo kılavuzu
├── PlaytesterResults/                # Örnek değerlendirme çıktıları (summary, telemetry, hybrid JSON ve heatmap PNG)
└── stage3_kinematic_report.json      # WASD_TestLevel analitik kinematik rapor örneği
```

---

## Deneysel Bulgular

Tüm deneyler tek bir dizüstü bilgisayarda GPU kullanılmadan (Intel Core i7-11800H CPU, 16 GB RAM; Unity `6000.3.11f1`, ML-Agents `4.2.0` / `1.1.0`, PyTorch `2.2.2`, Inference Engine `2.6.1` Burst) yürütülmüştür.

### 1. Görülmemiş Prosedürel Seviyelerde Tamamlama Oranı ($n = 400$ / hücre, Wilson %95 GA)

Eğitim tohumları $[0, 1{,}5 \times 10^9)$, değerlendirme tohumları $\ge 1{,}5 \times 10^9$ olarak kesin biçimde ayrılmıştır.

| Mekanik / Politika | Kademe 0 (En kolay) | Kademe 1 (Kolay) | Kademe 2 (Zor) | Kademe 3 (En zor) |
|---|---|---|---|---|
| **W/A/S/D — PPO v3 (egosentrik)** | **%98,5** [96,8–99,3] | **%98,5** [96,8–99,3] | **%97,5** [95,5–98,6] | **%91,5** [88,4–93,9] |
| W/A/S/D — PPO v2 (dünya çerçevesi) | %70,5 [65,9–74,8] | %69,5 [64,8–73,8] | %67,0 [62,2–71,4] | %57,2 [52,4–62,0] |
| W/A/S/D — Kural tabanlı | %100,0 [99,0–100] | %87,7 [84,2–90,6] | %59,8 [54,9–64,4] | %24,8 [20,8–29,2] |
| W/A/S/D — Rastgele | %0,0 [0,0–1,0] | %0,0 [0,0–1,0] | %0,0 [0,0–1,0] | %0,0 [0,0–1,0] |
| **Sadece zıplama — PPO v3 (egosentrik)** | **%100,0** [99,0–100] | **%79,8** [75,5–83,4] | **%51,0** [46,1–55,9] | **%20,3** [16,6–24,5] |
| Sadece zıplama — PPO v2 (dünya çerçevesi) | %99,8 [98,6–100] | %57,7 [52,9–62,5] | %21,3 [17,5–25,5] | %6,8 [4,7–9,6] |
| Sadece zıplama — Kural tabanlı | %80,0 [75,8–83,6] | %51,5 [46,6–56,4] | %21,8 [18,0–26,1] | %7,5 [5,3–10,5] |
| Sadece zıplama — Rastgele | %40,5 [35,8–45,4] | %13,2 [10,3–16,9] | %2,7 [1,5–4,9] | %0,0 [0,0–1,0] |

- **Egosentrik çerçevenin etkisi:** Dünya çerçevesiyle eğitilen `v2` modeli sola ilerleyen **473 test bölümünün hiçbirini (%0)** tamamlayamazken, egosentrik `v3` modeli sola ilerleyen bölümlerde **%98,4 / %99,1 / %96,6 / %89,3** başarıya ulaşmış ve son kademeye 4 kat daha hızlı (`0,5M` adım vs `2M` adım) geçmiştir.

### 2. Kinematik Analizör Doğruluğu (Bağımsız Fizik Motoru Kâhini, 3000 Görülmemiş Çift)

`Physics2D.Simulate` üzerinde çift başına $13 \times 6 \times 4 = 312$ deneme (tohum `777001`, toplam 15,4 milyon fizik adımı, 96,9 sn; pozitif sınıf = imkânsız):

| Mekanik / Analizör | $n$ | DP | YP (Yanlış Alarm) | YN | Doğruluk | Kesinlik | Duyarlılık |
|---|---:|---:|---:|---:|---:|---:|---:|
| **W/A/S/D (düzeltmeli)** | 1500 | 465 | **0** | 2 | **%99,87** | **%100** | **%99,57** |
| W/A/S/D (düzeltmesiz) | 1500 | 438 | 0 | 29 | %98,07 | %100 | %93,79 |
| **Sadece zıplama (düzeltmeli)** | 1500 | 497 | **0** | 3 | **%99,80** | **%100** | **%99,40** |
| Sadece zıplama (düzeltmesiz) | 1500 | 476 | 0 | 24 | %98,40 | %100 | %95,20 |

### 3. Gerçek Oyun Sahneleri, Auto-Fix ve Hızlandırma

| Sahne | Politika | Tamamlama | Başarısızlık Dağılımı | Hibrit Hüküm |
|---|---|---:|---|---|
| `WASD_TestLevel` (orijinal, 7,0 m boşluk) | PPO v3 | 0/60 | 59 çukur dikeni, 1 uçurum | `Ground_05 → Ground_06`: `CONFIRMED_IMPOSSIBLE` |
| `WASD_TestLevel` (orijinal) | Kural tabanlı | 0/60 | 60 takılma | `Ground_05 → Ground_06`: `CONFIRMED_IMPOSSIBLE` |
| **`WASD_TestLevel` (Auto-Fix, $\Delta x = -1{,}94\text{ m}$)** | **PPO v3** | **60/60** | — | **7/7 geçiş `OK`** |
| `WASD_TestLevel` (Auto-Fix) | Kural tabanlı | 60/60 | — | 7/7 geçiş `OK` |
| **`TreeLechesSlide Level1`** | **Kural tabanlı** | **60/60** | — | **7/7 geçiş `OK`** |
| `TreeLechesSlide Level1` | PPO v3 | 10/60 | 38 takılma, 12 kamera dışı | 7/7 geçiş en az 1 kez geçildi (`OK`) |

- **Test hızlandırma:** Tek ajanlı sahne testinde `TimeScale = 50` ile **$\approx 48\times$** (ör. `Level1` 60 epizot: gerçek zamanlı `8,6 dk` yerine `11 sn`; `20×` ve `50×` hızda fizik sonuçları özdeş), 16 paralel arenalı prosedürel değerlendirmede **$\approx 290\times$** hızlanma ölçülmüştür.

| Auto-Fix Sonrası `WASD_TestLevel` (PPO 60/60) | `TreeLechesSlide Level1` (PPO 2D Isı Haritası) |
|---|---|
| ![WASD Auto-Fix Heatmap](PlaytesterResults/WASD_TestLevel_ppo_heatmap.png) | ![Level1 PPO Heatmap](PlaytesterResults/Level1_ppo_heatmap.png) |

---

## Kurulum ve Unity Editor Kullanımı

### Gereksinimler
- **Unity `6000.3.11f1`** (Unity Hub üzerinden proje açıldığında `Packages/manifest.json` içindeki `com.unity.ml-agents 4.2.0` ve `com.unity.ai.inference 2.6.1` otomatik yüklenir).
- Eğitilmiş `v3` ONNX modelleri `Assets/Playtester/Models/` altında projeyle birlikte gelir; yalnızca otonom test ve analiz çalıştırmak için **Python gerekmez**.

### Adım Adım Çalıştırma (Örnek Demo Akışı)
1. Unity'de `Assets/Scenes/WASD_TestLevel.unity` (veya `Assets/Scenes/Level1.unity`) sahnesini açın.
2. Üst menüden **AI Playtester → 3. Otonom Playtester ve 2D Heatmap Analiz Penceresi** penceresini açın.
3. SceneView'da **2D** ve **Gizmos** seçeneklerinin açık olduğundan emin olun.
4. **"Mevcut Oyunu Tara, Kuralları Oku ve AI Botu Kur"** düğmesine basın. Araç oyuncuyu, fiziği, kontrol mekaniğini ve platformları otomatik tespit eder. (Normal Unity `Play` tuşu her zaman sizin klavye kontrolünüzde çalışmaya devam eder.)
5. **"Kinematik Analiz & JSON Üret"** düğmesine basın: `Ground_05 → Ground_06` arasındaki 7,0 m'lik boşluk kırmızı olarak işaretlenir ve `-1,94 m` kaydırma önerisi çıkar.
6. Politika olarak **Eğitilmiş PPO Modeli (ONNX)**, Epizot **60**, TimeScale **20** seçip **"Hızlandırılmış Otonom Testi Başlat"** düğmesine tıklayın. Sonuçlar ve 2D ısı haritası Play modunda canlı olarak görüntülenir; JSON/PNG çıktıları `PlaytesterResults/` klasörüne otomatik kaydedilir.
7. Play modundan çıkıp **"İmkânsız Platformları Otomatik Onar (Auto-Fix)"** düğmesine basın (`Ctrl+Z` ile geri alınabilir) ve testi tekrarlayarak bölümün 60/60 geçildiğini doğrulayın.

Ayrıntılı kullanım notları için bkz. [`Docs/PLAYTESTER_KULLANIM.md`](Docs/PLAYTESTER_KULLANIM.md).

---

## Komut Satırı (Batchmode) Deneyleri ve Birim Testleri

Unity Editor kapalıyken aşağıdaki PowerShell komutlarıyla tüm deneyler ve 14 birim testi tekrar üretilebilir:

```powershell
$U = "C:\Program Files\Unity\Hub\Editor\6000.3.11f1\Editor\Unity.exe"
$P = "<proje_yolu>\TreeLechesSlide"

# 1) 14 adet EditMode birim testi
& $U -batchmode -nographics -projectPath $P -runTests -testPlatform EditMode -testResults tests.xml

# 2) Görülmemiş prosedürel seviyelerde değerlendirme (400 epizot, 16 paralel arena)
$env:PT_MECH="platformer"; $env:PT_STAGE="3"; $env:PT_POLICY="model"
$env:PT_MODEL="Assets/Playtester/Models/PlaytesterPlatformer.onnx"; $env:PT_EPISODES="400"
$env:PT_OUT="PlaytesterResults/eval"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.EvaluateGenerated -logFile eval.log

# 3) Mevcut bir sahnede uçtan uca otonom test
$env:PT_SCENE="Assets/Scenes/WASD_TestLevel.unity"; $env:PT_POLICY="model"; $env:PT_EPISODES="60"; $env:PT_TIMESCALE="50"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.EvaluateScene -logFile scene.log

# 4) Auto-Fix ile düzeltilmiş kopya sahne üretme
$env:PT_SCENE="Assets/Scenes/WASD_TestLevel.unity"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.AutoFixScene -logFile fix.log

# 5) Bağımsız fizik motoru kâhini doğruluk deneyi (mekanik başına 1500 çift)
$env:PT_PAIRS="1500"; $env:PT_SEED="777001"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.RunTransitionOracle -logFile oracle.log
```

---

## PPO Eğitimini Yeniden Çalıştırma

Sıfırdan model eğitmek için Python `3.10` sanal ortamı kurup şu adımları izleyebilirsiniz:

1. Unity üst menüsünden **AI Playtester → Eğitim → Eğitim Oynatıcısını Derle (Windows)** komutuyla grafiksiz eğitim oynatıcısını (`PlaytesterTraining.exe`) derleyin.
2. Python `3.10` ortamına bağımlılıkları kurun:
   ```powershell
   pip install mlagents==1.1.0 torch==2.2.2 "setuptools<70"
   ```
3. İki davranışı (`PlaytesterPlatformer` ve `PlaytesterJumpOnly`) eş zamanlı eğitin:
   ```powershell
   python -m mlagents.trainers.learn config/playtester_ppo.yaml `
     --run-id=playtester_v3 `
     --env=C:/PlaytesterML/builds/PlaytesterTraining/PlaytesterTraining.exe `
     --num-envs=4 --no-graphics
   ```
4. Eğitim tamamlandığında üretilen `.onnx` dosyalarını `Assets/Playtester/Models/` klasörüne kopyalayın. İlerlemeyi `tensorboard --logdir results` ile izleyebilirsiniz.

---

## Bilinen Sınırlamalar ve Gelecek Çalışmalar

- **Mekanik kapsamı:** Çift zıplama, duvardan zıplama (wall-jump), atılma (dash), hareketli platformlar ve dinamik düşmanlar mevcut sürümde desteklenmemektedir.
- **Sadece-zıplama PPO politikası:** Havada yön kontrolü olmayan ve ardışık duvar dönüşleri içeren sahnelerde (`Level1`) mevcut belleksiz PPO politikası `10/60` başarıda kalmaktadır; bu tür sahnelerde araç içi **Kural Tabanlı** politika (`60/60`) kullanılması önerilir. İleride kural tabanlı gösterimlerle taklit öğrenmesi (BC / GAIL) ve LSTM bellek eklenmesi planlanmaktadır.
- **Deneysel kapsam:** Her eğitim ayarı tek tohumla (seed) yürütülmüş, ICM/müfredat/fizik rastgeleleştirmesi için ayrı ablasyon ve sistematik hiperparametre araması yapılmamıştır.

---

## Ekip ve Akademik Bilgi

Bu çalışma, **Sakarya Üniversitesi Bilgisayar ve Bilişim Bilimleri Fakültesi Bilgisayar Mühendisliği Bölümü** **BSM 401 Bilgisayar Mühendisliği Tasarımı** dersi (2026–2027 Güz Dönemi) kapsamında geliştirilmiştir.

| Rol | Ad Soyad | Öğrenci No | Başlıca Sorumluluk Alanları |
|---|---|---|---|
| **Geliştirici** | Emirhan Kazım Yücel | `G221210065` | Kinematik analizör, kâhin doğrulaması, ML-Agents ödül/gözlem tasarımı ve PPO eğitimi |
| **Geliştirici** | Ahmet Tarık Türkmen | `G221210087` | Unity 2D fizik ortamı, prosedürel müfredat parkurları, telemetri, 2D ısı haritası ve Editor penceresi |
| **Danışman** | Dr. Öğr. Üyesi Ulaş Yurtsever | — | Proje danışmanlığı |
