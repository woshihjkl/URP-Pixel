using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace IsoPixel.EditorTools
{
    /// <summary>
    /// 往当前场景里搭一套轻松风的装饰：小屋、果树、栅栏、花丛、池塘、篝火和一条小路。
    ///
    /// 所有东西都由代码生成，所以改颜色、改位置都能改这一个文件重跑，
    /// 不用在场景里一个个拖。重复执行会先删掉旧的 Decor 根节点再重建，
    /// 但不会动场景里其它对象。
    ///
    /// 位置是围绕原点的：小屋在左前，池塘在右后，篝火在中间偏右，
    /// 小路从小屋门口一路铺到篝火旁边。
    /// </summary>
    public static class SceneDecorBuilder
    {
        private const string MaterialDir = "Assets/Materials/Decor";
        private const string RootName = "Decor";

        // ---------------- 配色 ----------------
        // 轻松风的关键是：低饱和、暖偏黄、阴影不要压太黑。
        // 这几个颜色都控制在中高明度，暗部只比中间调深一档，看起来才松。
        private static readonly Color WallCream = Hex("F3E7D0");   // 墙面奶油白
        private static readonly Color RoofClay = Hex("C9694F");    // 屋顶陶土红
        private static readonly Color WoodDark = Hex("6B4B33");    // 深木：门、窗框、栅栏
        private static readonly Color WoodMid = Hex("9C7A55");     // 中木：树干、木板
        private static readonly Color LeafLight = Hex("8CC26A");   // 亮叶
        private static readonly Color LeafDark = Hex("5A8F4C");    // 暗叶
        private static readonly Color StoneLight = Hex("A8AEB4");  // 石头亮面
        private static readonly Color StoneDark = Hex("7C8288");   // 石头暗面
        private static readonly Color WaterBlue = Hex("79B2D4");   // 水面
        private static readonly Color PathSand = Hex("DCC79B");    // 小路
        private static readonly Color FlowerPink = Hex("E8A2C0");
        private static readonly Color FlowerYellow = Hex("F2C96B");
        private static readonly Color FlowerWhite = Hex("F6F2E6");
        private static readonly Color FlameOrange = Hex("F2914E");

        private static readonly Dictionary<string, Material> MaterialCache = new Dictionary<string, Material>();

        [MenuItem("Tools/IsoPixel/搭建场景装饰", priority = 15)]
        public static void Build()
        {
            // 先清掉上一次生成的东西，避免重复执行时叠一堆
            GameObject oldRoot = GameObject.Find(RootName);
            if (oldRoot != null)
            {
                Undo.DestroyObjectImmediate(oldRoot);
            }

            MaterialCache.Clear();
            EnsureFolder(MaterialDir);

            GameObject root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, "Build Decor");

            BuildHouse(root.transform);
            BuildTrees(root.transform);
            BuildFence(root.transform);
            BuildFlowers(root.transform);
            BuildPond(root.transform);
            BuildCampfire(root.transform);
            BuildSign(root.transform);
            BuildPath(root.transform);
            BuildRocks(root.transform);

            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            Debug.Log("[IsoPixel] 场景装饰已生成，改色改位置都在 Assets/Editor/SceneDecorBuilder.cs 里。");
        }

        // ---------------- 小屋 ----------------
        // 墙 + 双坡屋顶 + 门 + 窗 + 烟囱。屋顶用两块旋转的板拼成人字形，
        // 比用锥体更像小木屋。
        private static void BuildHouse(Transform parent)
        {
            Vector3 center = new Vector3(-7f, 0f, -5f);

            GameObject house = new GameObject("House");
            house.transform.SetParent(parent, false);
            house.transform.position = center;

            Material wall = GetMaterial("M_Wall", WallCream);
            Material wood = GetMaterial("M_WoodMid", WoodMid);
            Material woodDark = GetMaterial("M_WoodDark", WoodDark);
            Material roof = GetMaterial("M_Roof", RoofClay);

            // 墙体：4 宽 2.8 高 4 深
            Part(house.transform, PrimitiveType.Cube, "Body", new Vector3(0f, 1.4f, 0f),
                new Vector3(4f, 2.8f, 4f), wall);

            // 屋顶两块板，各自绕 Z 轴转 ±34 度，拼成屋脊
            for (int i = 0; i < 2; i++)
            {
                float sign = i == 0 ? -1f : 1f;
                Part(house.transform, PrimitiveType.Cube, "Roof_Slab_" + i,
                    new Vector3(sign * 1.05f, 3.15f, 0f),
                    new Vector3(2.5f, 0.18f, 4.5f), roof,
                    Quaternion.Euler(0f, 0f, sign * -34f));
            }

            // 门：贴在正面（+Z 方向），稍微往外挪一点避免和墙闪烁
            Part(house.transform, PrimitiveType.Cube, "Door", new Vector3(0f, 0.9f, 2.02f),
                new Vector3(0.9f, 1.8f, 0.08f), woodDark);

            // 门把手和台阶
            Part(house.transform, PrimitiveType.Cube, "Knob", new Vector3(0.3f, 0.95f, 2.08f),
                new Vector3(0.1f, 0.1f, 0.06f), GetMaterial("M_StoneLight", StoneLight));
            Part(house.transform, PrimitiveType.Cube, "Step", new Vector3(0f, 0.07f, 2.3f),
                new Vector3(1.4f, 0.14f, 0.5f), GetMaterial("M_Stone", StoneDark));

            // 两扇窗：窗框用深木，玻璃用一点偏冷的水蓝，提亮整面墙
            Vector3[] windowPos = { new Vector3(-1.15f, 1.75f, 2.02f), new Vector3(1.15f, 1.75f, 2.02f) };
            for (int i = 0; i < windowPos.Length; i++)
            {
                Part(house.transform, PrimitiveType.Cube, "Window_Frame_" + i, windowPos[i],
                    new Vector3(0.85f, 0.85f, 0.08f), woodDark);
                Part(house.transform, PrimitiveType.Cube, "Window_Glass_" + i,
                    windowPos[i] + new Vector3(0f, 0f, 0.02f),
                    new Vector3(0.65f, 0.65f, 0.06f), GetMaterial("M_WindowGlass", Hex("CBE6F0")));
                // 十字窗棂
                Part(house.transform, PrimitiveType.Cube, "Window_BarH_" + i,
                    windowPos[i] + new Vector3(0f, 0f, 0.04f),
                    new Vector3(0.65f, 0.06f, 0.04f), woodDark);
                Part(house.transform, PrimitiveType.Cube, "Window_BarV_" + i,
                    windowPos[i] + new Vector3(0f, 0f, 0.04f),
                    new Vector3(0.06f, 0.65f, 0.04f), woodDark);
            }

            // 烟囱和飘出来的一小团烟
            Part(house.transform, PrimitiveType.Cube, "Chimney", new Vector3(1.1f, 3.6f, -1.1f),
                new Vector3(0.5f, 1.1f, 0.5f), GetMaterial("M_StoneLight2", StoneLight));
            for (int i = 0; i < 3; i++)
            {
                Part(house.transform, PrimitiveType.Sphere, "Smoke_" + i,
                    new Vector3(1.1f + i * 0.18f, 4.35f + i * 0.35f, -1.1f),
                    Vector3.one * (0.3f + i * 0.08f), GetMaterial("M_Smoke", Hex("E9EEF2")));
            }
        }

        // ---------------- 果树 ----------------
        // 树干用圆柱，树冠用三个球错开堆，形成不规则的团块。
        // 位置固定，保证每次重建长得一样。
        private static void BuildTrees(Transform parent)
        {
            GameObject group = new GameObject("Trees");
            group.transform.SetParent(parent, false);

            Material trunk = GetMaterial("M_WoodMid", WoodMid);
            Material leafA = GetMaterial("M_LeafLight", LeafLight);
            Material leafB = GetMaterial("M_LeafDark", LeafDark);

            Vector3[] spots = { new Vector3(4f, 0f, -9f), new Vector3(-11f, 0f, 3f), new Vector3(9f, 0f, 8f) };
            for (int i = 0; i < spots.Length; i++)
            {
                GameObject tree = new GameObject("Tree_" + i);
                tree.transform.SetParent(group.transform, false);
                tree.transform.position = spots[i];

                float height = 1.6f + i * 0.25f;
                Part(tree.transform, PrimitiveType.Cylinder, "Trunk", new Vector3(0f, height, 0f),
                    new Vector3(0.28f, height, 0.28f), trunk);

                // 三团树冠，一高两低，颜色一亮一暗交替
                Part(tree.transform, PrimitiveType.Sphere, "Crown_Main",
                    new Vector3(0f, height * 2f + 0.55f, 0f),
                    new Vector3(2.4f, 2.1f, 2.4f), leafA);
                Part(tree.transform, PrimitiveType.Sphere, "Crown_L",
                    new Vector3(-0.9f, height * 2f + 0.1f, 0.15f),
                    new Vector3(1.5f, 1.3f, 1.5f), leafB);
                Part(tree.transform, PrimitiveType.Sphere, "Crown_R",
                    new Vector3(0.85f, height * 2f + 0.2f, -0.2f),
                    new Vector3(1.4f, 1.2f, 1.4f), leafB);
            }
        }

        // ---------------- 栅栏 ----------------
        // 沿 Z = -14 一排立柱，柱子之间两根横杆。只在左半边围一段，
        // 留出通往池塘的口子，别把场景围死。
        private static void BuildFence(Transform parent)
        {
            GameObject group = new GameObject("Fence");
            group.transform.SetParent(parent, false);

            Material wood = GetMaterial("M_WoodMid", WoodMid);
            Material woodDark = GetMaterial("M_WoodDark", WoodDark);

            float z = -14f;
            for (int i = 0; i < 7; i++)
            {
                float x = -12f + i * 2f;
                Part(group.transform, PrimitiveType.Cube, "Post_" + i,
                    new Vector3(x, 0.55f, z), new Vector3(0.16f, 1.1f, 0.16f), woodDark);

                if (i < 6)
                {
                    Part(group.transform, PrimitiveType.Cube, "Rail_High_" + i,
                        new Vector3(x + 1f, 0.8f, z), new Vector3(2f, 0.1f, 0.08f), wood);
                    Part(group.transform, PrimitiveType.Cube, "Rail_Low_" + i,
                        new Vector3(x + 1f, 0.45f, z), new Vector3(2f, 0.1f, 0.08f), wood);
                }
            }
        }

        // ---------------- 花丛 ----------------
        // 每丛是一堆 0.08 的小方块，颜色在粉/黄/白里随机取。
        // 用固定随机种子，重建时不会变位置。
        private static void BuildFlowers(Transform parent)
        {
            GameObject group = new GameObject("Flowers");
            group.transform.SetParent(parent, false);

            Material stem = GetMaterial("M_LeafDark2", LeafDark);
            Material pink = GetMaterial("M_FlowerPink", FlowerPink);
            Material yellow = GetMaterial("M_FlowerYellow", FlowerYellow);
            Material white = GetMaterial("M_FlowerWhite", FlowerWhite);

            Random.InitState(20250401);
            Vector3[] clusters = { new Vector3(-4f, 0f, 1f), new Vector3(-9f, 0f, -1.5f), new Vector3(2f, 0f, 6f) };

            for (int c = 0; c < clusters.Length; c++)
            {
                for (int i = 0; i < 14; i++)
                {
                    Vector3 offset = new Vector3(Random.Range(-1.6f, 1.6f), 0f, Random.Range(-1.6f, 1.6f));
                    Vector3 basePos = clusters[c] + offset;
                    float h = Random.Range(0.22f, 0.4f);

                    Part(group.transform, PrimitiveType.Cylinder, "Stem",
                        basePos + new Vector3(0f, h * 0.5f, 0f), new Vector3(0.04f, h * 0.5f, 0.04f), stem);

                    Material petal = Random.value < 0.45f ? pink : (Random.value < 0.5f ? yellow : white);
                    Part(group.transform, PrimitiveType.Cube, "Petal",
                        basePos + new Vector3(0f, h, 0f),
                        Vector3.one * Random.Range(0.1f, 0.15f), petal,
                        Quaternion.Euler(0f, Random.Range(0f, 90f), 0f));
                }
            }
        }

        // ---------------- 池塘 ----------------
        // 一块压扁的圆柱当水面，外面套一圈稍大的深色石头当岸，
        // 再撒几块石头进去，让它看起来不是个纯圆饼。
        private static void BuildPond(Transform parent)
        {
            GameObject group = new GameObject("Pond");
            group.transform.SetParent(parent, false);
            group.transform.position = new Vector3(11f, 0f, 7f);

            Part(group.transform, PrimitiveType.Cylinder, "Bank",
                new Vector3(0f, 0.04f, 0f), new Vector3(6.4f, 0.04f, 6.4f),
                GetMaterial("M_StoneDefault", StoneDark));
            Part(group.transform, PrimitiveType.Cylinder, "Water",
                new Vector3(0f, 0.075f, 0f), new Vector3(5.6f, 0.03f, 5.6f),
                GetMaterial("M_Water", WaterBlue));

            Random.InitState(77);
            for (int i = 0; i < 5; i++)
            {
                float a = i * Mathf.PI * 2f / 5f;
                Part(group.transform, PrimitiveType.Sphere, "Bank_Rock_" + i,
                    new Vector3(Mathf.Cos(a) * 3.4f, 0.18f, Mathf.Sin(a) * 3.4f),
                    new Vector3(0.9f, 0.55f, 0.8f), GetMaterial("M_StoneLight3", StoneLight),
                    Quaternion.Euler(0f, a * 57f, 0f));
            }
        }

        // ---------------- 篝火 ----------------
        // 石头围一圈，中间三根木头交叉，顶上放个暖色方块当火苗，
        // 再加一盏暖色点光源，夜里会把周围照出橘色的光。
        private static void BuildCampfire(Transform parent)
        {
            GameObject group = new GameObject("Campfire");
            group.transform.SetParent(parent, false);
            group.transform.position = new Vector3(1f, 0f, 8f);

            Material stone = GetMaterial("M_StoneLight4", StoneLight);
            Material log = GetMaterial("M_WoodDark2", WoodDark);
            Material flame = GetMaterial("M_Flame", FlameOrange);

            for (int i = 0; i < 6; i++)
            {
                float a = i * Mathf.PI * 2f / 6f;
                Part(group.transform, PrimitiveType.Sphere, "Stone_" + i,
                    new Vector3(Mathf.Cos(a) * 1.1f, 0.15f, Mathf.Sin(a) * 1.1f),
                    new Vector3(0.45f, 0.35f, 0.45f), stone);
            }

            for (int i = 0; i < 3; i++)
            {
                Part(group.transform, PrimitiveType.Cylinder, "Log_" + i,
                    new Vector3(0f, 0.2f, 0f), new Vector3(0.12f, 0.8f, 0.12f), log,
                    Quaternion.Euler(0f, i * 60f, 90f));
            }

            Part(group.transform, PrimitiveType.Cube, "Flame", new Vector3(0f, 0.5f, 0f),
                new Vector3(0.45f, 0.7f, 0.45f), flame, Quaternion.Euler(0f, 45f, 0f));

            GameObject lightGo = new GameObject("FireLight");
            lightGo.transform.SetParent(group.transform, false);
            lightGo.transform.localPosition = new Vector3(0f, 1.2f, 0f);
            Light fireLight = lightGo.AddComponent<Light>();
            fireLight.type = LightType.Point;
            fireLight.color = new Color(1f, 0.72f, 0.42f);
            fireLight.range = 7f;
            fireLight.intensity = 1.6f;
            fireLight.shadows = LightShadows.None;
        }

        // ---------------- 木牌 ----------------
        // 一根柱子加两块板。这里不放文字，纯装饰。
        private static void BuildSign(Transform parent)
        {
            GameObject group = new GameObject("Sign");
            group.transform.SetParent(parent, false);
            group.transform.position = new Vector3(-2.5f, 0f, -2.2f);

            Material wood = GetMaterial("M_WoodMid2", WoodMid);
            Material dark = GetMaterial("M_WoodDark3", WoodDark);

            Part(group.transform, PrimitiveType.Cube, "Post", new Vector3(0f, 0.7f, 0f),
                new Vector3(0.12f, 1.4f, 0.12f), dark);
            Part(group.transform, PrimitiveType.Cube, "Board", new Vector3(0f, 1.25f, 0.02f),
                new Vector3(1.5f, 0.55f, 0.08f), wood, Quaternion.Euler(0f, 12f, 0f));
        }

        // ---------------- 小路 ----------------
        // 一串压扁的方块从门口铺到篝火边，每个稍微转一点角度，
        // 看起来是随手铺的而不是贴的一条直线。
        private static void BuildPath(Transform parent)
        {
            GameObject group = new GameObject("Path");
            group.transform.SetParent(parent, false);

            Material sand = GetMaterial("M_PathSand", PathSand);
            Random.InitState(1234);

            Vector3 from = new Vector3(-7f, 0f, -2.4f);
            Vector3 to = new Vector3(0.5f, 0f, 7.2f);
            const int steps = 12;
            for (int i = 0; i < steps; i++)
            {
                float t = i / (float)(steps - 1);
                Vector3 p = Vector3.Lerp(from, to, t);
                p.x += Mathf.Sin(t * 3.1f) * 0.5f;
                Part(group.transform, PrimitiveType.Cube, "Stone_" + i,
                    new Vector3(p.x, 0.03f, p.z),
                    new Vector3(0.75f + Random.Range(-0.1f, 0.1f), 0.05f, 0.75f + Random.Range(-0.1f, 0.1f)),
                    sand, Quaternion.Euler(0f, Random.Range(-18f, 18f), 0f));
            }
        }

        // ---------------- 野石 ----------------
        // 几块压扁的球，随机缩放和旋转。位置固定，避免重建时乱跑。
        private static void BuildRocks(Transform parent)
        {
            GameObject group = new GameObject("Rocks");
            group.transform.SetParent(parent, false);

            Material light = GetMaterial("M_StoneLight5", StoneLight);
            Material dark = GetMaterial("M_StoneDark2", StoneDark);

            Random.InitState(999);
            Vector3[] spots = { new Vector3(-3f, 0f, -10f), new Vector3(6f, 0f, 2f), new Vector3(-13f, 0f, -6f) };
            for (int i = 0; i < spots.Length; i++)
            {
                Part(group.transform, PrimitiveType.Sphere, "Rock_" + i,
                    spots[i] + new Vector3(0f, 0.25f, 0f),
                    new Vector3(Random.Range(0.8f, 1.4f), Random.Range(0.45f, 0.8f), Random.Range(0.8f, 1.4f)),
                    i % 2 == 0 ? light : dark,
                    Quaternion.Euler(Random.Range(-8f, 8f), Random.Range(0f, 360f), Random.Range(-8f, 8f)));
            }
        }

        // ---------------- 工具函数 ----------------
        // 生成一个图元并套上材质。图元自带的碰撞体直接删掉——
        // 这些是纯装饰，留着会挡住相机和未来可能的寻路。
        private static GameObject Part(Transform parent, PrimitiveType type, string name,
            Vector3 localPos, Vector3 localScale, Material material, Quaternion? rotation = null)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localScale = localScale;
            if (rotation.HasValue)
            {
                go.transform.localRotation = rotation.Value;
            }

            Collider collider = go.GetComponent<Collider>();
            if (collider != null)
            {
                Object.DestroyImmediate(collider);
            }

            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                renderer.sharedMaterial = material;
            }

            return go;
        }

        // 按名字取材质，没有就新建一个。同一次生成里重复调用不会重复建资源。
        // 颜色只给基色，亮部/中间调/暗部按固定比例推出来，
        // 这样只要改一个基色，整块明暗关系是自洽的。
        private static Material GetMaterial(string name, Color baseColor)
        {
            if (MaterialCache.TryGetValue(name, out Material cached))
            {
                return cached;
            }

            string path = MaterialDir + "/" + name + ".mat";
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                Shader shader = Shader.Find("IsoPixel/ToonLit");
                if (shader == null)
                {
                    Debug.LogWarning("[IsoPixel] 找不到 IsoPixel/ToonLit，退回到 URP/Lit。");
                    shader = Shader.Find("Universal Render Pipeline/Lit");
                }

                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }

            material.SetColor("_BaseColor", baseColor);
            material.SetColor("_HighlightColor", Shade(baseColor, 1.18f));
            material.SetColor("_MidtoneColor", Shade(baseColor, 0.88f));
            material.SetColor("_ShadowColor", Shade(baseColor, 0.62f));
            material.SetFloat("_Cuts", 3f);
            material.SetFloat("_Steepness", 1f);
            material.SetFloat("_Wrap", 0.12f);
            material.SetFloat("_ThresholdGradientSize", 0f);
            EditorUtility.SetDirty(material);

            MaterialCache[name] = material;
            return material;
        }

        // 亮度乘一个系数，同时保证不超过 1，避免亮部溢出成死白
        private static Color Shade(Color c, float factor)
        {
            return new Color(
                Mathf.Clamp01(c.r * factor),
                Mathf.Clamp01(c.g * factor),
                Mathf.Clamp01(c.b * factor),
                c.a);
        }

        private static Color Hex(string hex)
        {
            ColorUtility.TryParseHtmlString("#" + hex, out Color c);
            return c;
        }

        // 这里用 Directory.Exists 而不是 AssetDatabase.IsValidFolder，
        // 因为后者在文件夹还没被导入时可能返回 false。
        private static void EnsureFolder(string path)
        {
            string projectRoot = System.IO.Directory.GetCurrentDirectory();
            string full = System.IO.Path.Combine(projectRoot, path);
            if (!System.IO.Directory.Exists(full))
            {
                System.IO.Directory.CreateDirectory(full);
                AssetDatabase.Refresh();
            }
        }
    }
}
