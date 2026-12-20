# AI Playtester — Kullanım ve Demo Kılavuzu

Unity 6000.3.11f1 · com.unity.ml-agents 4.2.0 · com.unity.ai.inference 2.6.1

## 1. Bir oyuna ekleme (editör içinden)

1. Test edilecek sahneyi açın (örn. `Assets/Scenes/Level1.unity` veya `Assets/Scenes/WASD_TestLevel.unity`).
2. **AI Playtester → 3. Otonom Playtester ve 2D Heatmap Analiz Penceresi** menüsünü açın.
3. **"Mevcut Oyunu Tara, Kuralları Oku ve AI Botu Kur"** düğmesine basın. Araç:
   - Player'ı, platformları, dikenleri, duvarları ve bitişi bulur;
   - oyuncu betiğinden hız, zıplama, yerçekimi ve coyote değerlerini okur;
   - kontrol mekaniğini tespit eder: **Sadece zıplama** (TreeLechesSlide) ya da **Sağ/sol + zıplama** (W/A/S/D);
   - Player'a ML-Agents bileşenlerini ekler. Normal Play modunda oyun yine elle oynanabilir.
4. **Kinematik Analiz & JSON Üret** — imkânsız geçişler SceneView'da kırmızı yay olarak çizilir.
5. **İmkânsız Platformları Otomatik Onar (Auto-Fix)** — hatalı platformları (ve üzerlerindeki dikenleri) geçilebilir konuma taşır. Ctrl+Z ile geri alınabilir.
6. **Otonom test** bölümü:
   - **Politika:** Eğitilmiş PPO Modeli (ONNX) / Kural Tabanlı / Rastgele.
   - Modeller varsayılan olarak `Assets/Playtester/Models/` klasöründen yüklenir.
   - Epizot sayısını ve TimeScale'i seçip testi başlatın.
7. Test bitince:
   - ısı haritası SceneView üzerine çizilir;
   - **Hibrit Rapor Üret**, analitik hükmü ampirik başarı oranlarıyla birleştirir (OK, HARD, CONFIRMED_IMPOSSIBLE…).

## 2. Demo senaryosu (sunum için önerilen sıra)

1. `WASD_TestLevel` sahnesini açın, Play'e basıp W/A/S/D ile kısaca oynayın. Ground_05 → Ground_06 arasındaki 7 m'lik boşluk geçilemez.
2. Play'den çıkın. Pencereden sırasıyla **Tara**, **Kinematik Analiz** çalıştırın. Kırmızı yay ve Auto-Fix önerisi (Δx ≈ −1.94 m) görünür.
3. PPO politikasıyla 30–50 epizot otonom test yapın. Isı haritasında ölümler boşlukta yoğunlaşır ve hibrit rapor `CONFIRMED_IMPOSSIBLE` verir.
   Isı haritası ve geçiş oranları yalnızca Play modundayken görünür; sonucu göstermeden Play'den çıkmayın.
4. Play'den çıkın, **Auto-Fix** uygulayın, testi tekrarlayın. Ajan bölümü tamamlar. Sahneyi kaydetmeyin.
5. `Level1` (TreeLechesSlide) sahnesinde aynı adımları uygulayın. Mekanik otomatik olarak "sadece zıplama" tespit edilir.
   Bu sahnede **Kural tabanlı** politikayı seçin: 60/60 tamamlar. PPO modeli Level1'i yalnızca 10/60 tamamlar (geçişlerin hepsini en az bir kez geçer, ancak duvar dönüşlerinde zayıftır).

## Modeller ve bilinen sınırlamalar

- Varsayılan modeller `Assets/Playtester/Models/` altındadır (v3, egosentrik gözlem, davranış başına 6M adım). Pencere açılınca otomatik yüklenir.
- Gözlem vektörü 57 boyutludur. Eski (v1/v2) ONNX modelleri bu sürümle uyumsuzdur.
- Ölçülen başarı (görülmemiş seviyeler, kademe 0–3): standart mekanik %98.5 / 98.5 / 97.5 / 91.5; sadece-zıplama %100 / 79.8 / 51.0 / 20.3.
- Sadece-zıplama oyunlarında duvar dönüşlü veya zarf sınırındaki bölümler için kural tabanlı politika daha güvenilirdir. Kinematik analiz ve hibrit rapor her iki politikayla da çalışır.

## 3. Komut satırı (tekrarlanabilir deneyler)

Unity Editor kapalıyken çalıştırılır. Parametreler ortam değişkenleriyle verilir.

```powershell
$U = "C:\Program Files\Unity\Hub\Editor\6000.3.11f1\Editor\Unity.exe"
$P = "<proje yolu>\TreeLechesSlide"

# Görülmemiş prosedürel seviyelerde değerlendirme
$env:PT_MECH="platformer"; $env:PT_STAGE="1"; $env:PT_POLICY="model"
$env:PT_MODEL="Assets/Playtester/Models/PlaytesterPlatformer.onnx"; $env:PT_EPISODES="400"; $env:PT_OUT="C:\PlaytesterML\results\eval"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.EvaluateGenerated -logFile eval.log

# Var olan bir sahnede değerlendirme
$env:PT_SCENE="Assets/Scenes/Level1.unity"; $env:PT_POLICY="model"; $env:PT_EPISODES="60"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.EvaluateScene -logFile scene.log

# Auto-Fix ile düzeltilmiş kopya üretme
$env:PT_SCENE="Assets/Scenes/WASD_TestLevel.unity"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.AutoFixScene -logFile fix.log

# Analizör doğruluk deneyi (gerçek fizik motoru kâhini)
$env:PT_PAIRS="1500"; $env:PT_SEED="777001"
& $U -batchmode -nographics -projectPath $P -executeMethod PlaytesterAI.EditorTools.PlaytesterBatch.RunTransitionOracle -logFile oracle.log

# EditMode testleri
& $U -batchmode -nographics -projectPath $P -runTests -testPlatform EditMode -testResults tests.xml
```

## 4. Eğitim (ML-Agents)

1. **AI Playtester → Eğitim → Eğitim Oynatıcısını Derle (Windows)**. Çıktı: `C:/PlaytesterML/builds/PlaytesterTraining/PlaytesterTraining.exe`.
2. Python 3.10 sanal ortamı kurun: `mlagents==1.1.0`, `torch==2.2.2` (CPU), `setuptools<70`.
3. Eğitimi başlatın:

```powershell
python -m mlagents.trainers.learn config/playtester_ppo.yaml --run-id=playtester_v3 --env=C:/PlaytesterML/builds/PlaytesterTraining/PlaytesterTraining.exe --num-envs=4 --no-graphics
```

4. Üretilen `PlaytesterJumpOnly.onnx` ve `PlaytesterPlatformer.onnx` dosyalarını `Assets/Playtester/Models/` klasörüne kopyalayın.
5. İlerlemeyi izlemek için: `tensorboard --logdir results`.
