#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace WasdDemo.EditorTools
{
    /// <summary>
    /// W/A/S/D test bölümünü (Assets/Scenes/WASD_TestLevel.unity) sıfırdan kurar.
    /// Bölümde bilerek bırakılmış BİR tasarım hatası vardır: Ground_05 → Ground_06 yatay boşluğu (7.0 m),
    /// karakterin efektif zıplama menzilini (~6.3 m) aşar. AI Playtester bu hatayı hem analitik olarak
    /// hem de ajan denemeleriyle (ampirik) tespit etmelidir.
    /// </summary>
    public static class WasdLevelBuilder
    {
        public const string ScenePath = "Assets/Scenes/WASD_TestLevel.unity";
        private static Sprite _sprite;

        [MenuItem("AI Playtester/Test Oyunu/WASD Test Bölümünü Oluştur")]
        public static void BuildScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Platformlar: (sol x, sağ x, üst y)
            float[,] plats =
            {
                { 0f, 6f, 0f },        // Ground_01 başlangıç
                { 8.5f, 12.5f, 1.5f }, // Ground_02
                { 15.5f, 21.5f, 0.5f },// Ground_03 (ortasında diken)
                { 23.5f, 26.5f, 2.5f },// Ground_04
                { 28.0f, 31.0f, 4.7f },// Ground_05
                { 38.0f, 42.0f, 4.2f },// Ground_06  ← HATA: 7.0 m boşluk
                { 43.5f, 48.0f, 1.0f },// Ground_07 (aşağı düşüş)
                { 51.5f, 56.0f, 2.0f } // Ground_08 bitiş
            };
            for (int i = 0; i < plats.GetLength(0); i++)
            {
                float l = plats[i, 0], r = plats[i, 1], top = plats[i, 2];
                CreateBox($"Ground_{i + 1:D2}", new Vector2((l + r) * 0.5f, top - 0.3f), new Vector2(r - l, 0.6f), false, new Color(0.35f, 0.55f, 0.3f));
            }

            GameObject spike = CreateBox("Spike_01", new Vector2(18.5f, 0.75f), new Vector2(0.8f, 0.5f), true, new Color(0.9f, 0.15f, 0.15f));
            spike.AddComponent<WasdHazard>();
            GameObject spike2 = CreateBox("Spike_02", new Vector2(35.0f, -2.0f), new Vector2(3.0f, 0.5f), true, new Color(0.9f, 0.15f, 0.15f));
            spike2.AddComponent<WasdHazard>();

            GameObject death = CreateBox("DeathZone", new Vector2(28f, -7f), new Vector2(90f, 1f), true, new Color(0.3f, 0f, 0.3f, 0.2f));
            death.AddComponent<WasdHazard>();

            CreateBox("Wall_Left", new Vector2(-0.8f, 3f), new Vector2(0.6f, 12f), false, new Color(0.5f, 0.4f, 0.3f));

            GameObject goal = CreateBox("FinishFlag", new Vector2(54.8f, 2.8f), new Vector2(0.8f, 1.6f), true, new Color(0.2f, 0.9f, 0.35f));
            goal.AddComponent<WasdGoal>();

            GameObject player = CreateBox("Player", new Vector2(1.0f, 0.55f), new Vector2(0.8f, 1.0f), false, new Color(0.25f, 0.6f, 1f));
            player.tag = "Player";
            Rigidbody2D rb = player.AddComponent<Rigidbody2D>();
            rb.gravityScale = 3f;
            rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            player.AddComponent<WasdPlayerController>();

            GameObject camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            Camera cam = camObj.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 7f;
            cam.backgroundColor = new Color(0.55f, 0.75f, 0.95f);
            cam.clearFlags = CameraClearFlags.SolidColor;
            camObj.transform.position = new Vector3(4f, 2.5f, -10f);
            camObj.AddComponent<WasdCameraFollow>().target = player.transform;

            System.IO.Directory.CreateDirectory("Assets/Scenes");
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddToBuildSettings(ScenePath);
            Debug.Log($"[WASD] Test bölümü oluşturuldu: {ScenePath}");
        }

        public static void AddToBuildSettings(string path)
        {
            var list = new System.Collections.Generic.List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (list.Exists(s => s.path == path)) return;
            list.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = list.ToArray();
        }

        private static GameObject CreateBox(string name, Vector2 center, Vector2 size, bool trigger, Color color)
        {
            GameObject go = new GameObject(name);
            go.transform.position = center;
            BoxCollider2D col = go.AddComponent<BoxCollider2D>();
            col.size = size;
            col.isTrigger = trigger;
            GameObject vis = new GameObject("Visual");
            vis.transform.SetParent(go.transform, false);
            vis.transform.localScale = new Vector3(size.x, size.y, 1f);
            SpriteRenderer sr = vis.AddComponent<SpriteRenderer>();
            sr.sprite = GetSprite();
            sr.color = color;
            return go;
        }

        private static Sprite GetSprite()
        {
            if (_sprite != null) return _sprite;
            const string path = "Assets/WasdTestGame/WhiteSquare.png";
            if (!System.IO.File.Exists(path))
            {
                Texture2D t = new Texture2D(4, 4);
                Color[] c = new Color[16];
                for (int i = 0; i < 16; i++) c[i] = Color.white;
                t.SetPixels(c);
                System.IO.File.WriteAllBytes(path, t.EncodeToPNG());
                AssetDatabase.ImportAsset(path);
                TextureImporter imp = (TextureImporter)AssetImporter.GetAtPath(path);
                imp.textureType = TextureImporterType.Sprite;
                imp.spritePixelsPerUnit = 4;
                imp.filterMode = FilterMode.Point;
                imp.SaveAndReimport();
            }
            _sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            return _sprite;
        }
    }
}
#endif
