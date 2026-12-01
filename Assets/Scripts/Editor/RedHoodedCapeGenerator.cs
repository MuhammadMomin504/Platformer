using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace CharacterCustomisationPotionRush
{
    /// <summary>
    /// Builds the red hooded cape prop procedurally around the base character (long cape with a pointed hem,
    /// shoulder capelet and rolled hood, with gold trim) and writes it as an OBJ into the auto-skin drop folder,
    /// which skins it to the skeleton and adds it to the prop library. The flower brooch is written as a separate
    /// rigid prop, so it rides on one bone and never bends or stretches with the cloth.
    /// Shape values are in the base character's own space: +z is the front, y is up, the character is ~1.31 tall.
    /// </summary>
    public static class RedHoodedCapeGenerator
    {
        private const string ObjPath = CharacterCustomisationPotionRushAutoSkinner.DropFolderPath + "/RedHoodedCape.obj";
        private const string BroochObjPath = CharacterCustomisationPotionRushAutoSkinner.DropFolderPath + "/RedHoodedCapeBrooch.obj";
        private const string MtlFileName = "RedHoodedCape.mtl";
        private const string MaterialFolder = "Assets/Art/Characters/Potion Rush Material";

        private const string RedGroup = "RedHoodedCape_Red";
        private const string LiningGroup = "RedHoodedCape_Lining";
        private const string GoldGroup = "RedHoodedCape_Gold";

        // Measured from character_animations_01 in its default pose.
        private const float CenterX = 0.01f;
        private const float CenterZ = 0.01f;

        private const float CapeTop = 0.905f;
        private const float CapeProfileBottom = 0.15f;
        private const float CapeletTop = 0.912f;
        private const float BroochY = 0.872f;
        private const float BroochRadius = 0.034f;

        /// <summary>Overall size of the cape, scaled around the top of the collar. 1 = as designed.</summary>
        private const float Scale = 1.1f;

        /// <summary>Unity mirrors X when it imports an OBJ, so faces are written reversed to keep them facing out.</summary>
        private const bool ReverseWindingOnExport = true;

        [MenuItem("Tools/Character Props/Generate Red Hooded Cape")]
        public static void GenerateFromMenu()
        {
            Debug.Log("[Red Hooded Cape] " + Execute());
        }

        public static string Execute()
        {
            var cape = new MeshBuilder();
            BuildCloth(cape, Cape());
            BuildCloth(cape, Capelet());
            BuildHood(cape);
            BuildLeafMotifs(cape, Cape());

            var brooch = new MeshBuilder();
            BuildBrooch(brooch);

            string folder = Path.GetDirectoryName(Path.GetFullPath(ObjPath));
            Directory.CreateDirectory(folder);
            // The whole cape (and the brooch on it) grows by Scale around the top of the collar, so it still sits on
            // the shoulders and only gets wider and longer.
            var neck = new Vector3(CenterX, CapeTop, CenterZ);
            Matrix4x4 grow = Matrix4x4.Translate(neck) * Matrix4x4.Scale(Vector3.one * Scale) * Matrix4x4.Translate(-neck);
            File.WriteAllText(Path.GetFullPath(ObjPath), cape.ToObj("RedHoodedCape", MtlFileName, grow, ReverseWindingOnExport));
            File.WriteAllText(Path.GetFullPath(BroochObjPath), brooch.ToObj("RedHoodedCapeBrooch", MtlFileName, grow, ReverseWindingOnExport));
            File.WriteAllText(Path.Combine(folder, MtlFileName), BuildMtl());

            Dictionary<string, Material> materials = EnsureMaterials();

            // The cloth bends with the body, legs and arms down to the elbows, so the forearms push it aside.
            // The wrists are left out because the hands swing so far in Run that they stretch the cloth, and the
            // head only twists the hood. Heavy smoothing spreads the arm influence over a wide area, which keeps
            // the cloth from stretching where arm-driven and body-driven parts meet. The brooch follows a single
            // bone so it keeps its shape.
            var clothSettings = new AutoSkinSettings
            {
                Mode = AutoSkinMode.Smooth,
                MinLimbShare = 0f,
                IgnoredBones = "Head_M, Wrist_L, Wrist_R",
                SmoothIterations = 50,
            };
            string error = Import(ObjPath, materials, clothSettings) ??
                           Import(BroochObjPath, materials, new AutoSkinSettings { Mode = AutoSkinMode.Rigid });
            if (error != null)
            {
                return error;
            }

            return Describe(ObjPath, cape) + "\n" + Describe(BroochObjPath, brooch);
        }

        /// <summary>
        /// Imports a written OBJ with calculated normals and the cape materials, and stores the auto-skin settings
        /// the drop folder bakes it with. Returns an error message, or null.
        /// </summary>
        private static string Import(string path, Dictionary<string, Material> materials, AutoSkinSettings settings)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(path) as ModelImporter;
            if (importer == null)
            {
                return "The OBJ was written but Unity did not import it as a model: " + path;
            }

            importer.importNormals = ModelImporterNormals.Calculate;
            importer.normalSmoothingAngle = 60f;
            importer.animationType = ModelImporterAnimationType.None;
            importer.importAnimation = false;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            foreach (KeyValuePair<string, Material> pair in materials)
            {
                importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), pair.Key), pair.Value);
            }

            // Keep a placement adjusted by hand in the Character Customisation tool.
            AutoSkinSettings previous = CharacterCustomisationPotionRushAutoSkinner.LoadSettings(AssetDatabase.LoadAssetAtPath<GameObject>(path));
            settings.Position = previous.Position;
            settings.Rotation = previous.Rotation;
            settings.Scale = previous.Scale;
            importer.userData = CharacterCustomisationPotionRushAutoSkinner.UserDataPrefix + JsonUtility.ToJson(settings);
            importer.SaveAndReimport();
            return null;
        }

        // ------------------------------------------------------------------------------------------------
        // Cloth layers
        // ------------------------------------------------------------------------------------------------

        private sealed class ClothSpec
        {
            public float Top;
            public Func<float, float> Hem;               // u (0..1 around, front edge to front edge) -> hem height
            public Func<float, float, float> RadiusX;    // (y, v) -> half width
            public Func<float, float, float> RadiusZ;    // (y, v) -> half depth
            public Func<float, float> Gap;               // v (0 top .. 1 hem) -> half-angle of the front opening
            public Func<float, float, float> Fold;       // (theta, v) -> radial multiplier
            public float Trim;
            public float Thickness;
            public int Columns;
            public int Rows;
        }

        private static float CapeProfile(float y)
        {
            float t = Mathf.Clamp01((CapeTop - y) / (CapeTop - CapeProfileBottom));
            return 1f - Mathf.Pow(1f - t, 2.2f);
        }

        private static float CapeRadiusX(float y) { return 0.13f + 0.25f * CapeProfile(y); }
        private static float CapeRadiusZ(float y) { return 0.11f + 0.16f * CapeProfile(y); }

        /// <summary>1 at the hem's points (front edges, sides and back), 0 half way between them.</summary>
        private static float HemPoints(float u)
        {
            float f = u * 4f;
            f -= Mathf.Floor(f);
            return Mathf.Abs(f - 0.5f) * 2f;
        }

        private static ClothSpec Cape()
        {
            return new ClothSpec
            {
                Top = CapeTop,
                Hem = u => 0.20f - 0.085f * Mathf.Pow(HemPoints(u), 1.6f),
                RadiusX = (y, v) => CapeRadiusX(y),
                RadiusZ = (y, v) => CapeRadiusZ(y),
                Gap = v => 0.10f + 0.32f * v,
                Fold = (theta, v) => 1f + 0.10f * Mathf.Pow(v, 1.3f) * Mathf.Sin(9f * theta + 0.6f),
                Trim = 0.03f,
                Thickness = 0.006f,
                Columns = 72,
                Rows = 36
            };
        }

        private static ClothSpec Capelet()
        {
            return new ClothSpec
            {
                Top = CapeletTop,
                // Gentle scallops, curving up into the front edges so the front corners are rounded.
                Hem = u =>
                {
                    float corner = 1f - Mathf.Clamp01(Mathf.Min(u, 1f - u) / 0.16f);
                    return 0.655f - 0.012f * Mathf.Cos(u * Mathf.PI * 2f * 3f) + 0.07f * corner * corner;
                },
                RadiusX = (y, v) => CapeRadiusX(y) + 0.022f + 0.07f * Mathf.Pow(v, 1.2f),
                RadiusZ = (y, v) => CapeRadiusZ(y) + 0.018f + 0.055f * Mathf.Pow(v, 1.2f),
                Gap = v => 0.13f + 1.30f * Mathf.Pow(v, 1.6f),
                Fold = (theta, v) => 1f + 0.03f * v * Mathf.Sin(9f * theta),
                Trim = 0.024f,
                Thickness = 0.006f,
                Columns = 64,
                Rows = 14
            };
        }

        /// <summary>
        /// A layer of cloth wrapped around the body and open at the front. It has an outside, a darker lining
        /// and rims joining them, with a gold band along both front edges and the hem.
        /// </summary>
        private static void BuildCloth(MeshBuilder builder, ClothSpec spec)
        {
            int columns = spec.Columns + 3;   // edge, trim line, interior..., trim line, edge
            int rows = spec.Rows + 2;         // top .. trim line (spec.Rows + 1 rows), then the hem
            const float edgeU = 0.01f;

            var outer = new Vector3[columns, rows];
            var uvs = new Vector2[columns, rows];

            for (int i = 0; i < columns; i++)
            {
                float u = i == 0 ? 0f : i == columns - 1 ? 1f : Mathf.Lerp(edgeU, 1f - edgeU, (i - 1f) / (columns - 3f));
                float hem = spec.Hem(u);

                for (int j = 0; j < rows; j++)
                {
                    float y = j < rows - 1 ? Mathf.Lerp(spec.Top, hem + spec.Trim, j / (rows - 2f)) : hem;
                    float v = Mathf.Clamp01((spec.Top - y) / (spec.Top - hem));

                    float rx = spec.RadiusX(y, v);
                    float rz = spec.RadiusZ(y, v);
                    float left = spec.Gap(v);
                    float right = Mathf.PI * 2f - left;

                    // Angle that puts the trim line one trim width (measured across the edge) in from the edge.
                    float arcRate = Mathf.Sqrt(Sq(rx * Mathf.Cos(left)) + Sq(rz * Mathf.Sin(left)));
                    const float dv = 0.01f;
                    float gapRate = (spec.Gap(Mathf.Min(1f, v + dv)) - spec.Gap(Mathf.Max(0f, v - dv))) /
                                    (Mathf.Min(1f, v + dv) - Mathf.Max(0f, v - dv));
                    float slope = arcRate * gapRate / Mathf.Max(0.001f, spec.Top - hem);
                    float trimAngle = Mathf.Min(spec.Trim * Mathf.Sqrt(1f + slope * slope) / arcRate, 0.25f * (right - left));

                    float theta;
                    if (i == 0) theta = left;
                    else if (i == columns - 1) theta = right;
                    else theta = Mathf.Lerp(left + trimAngle, right - trimAngle, (i - 1f) / (columns - 3f));

                    float fold = spec.Fold(theta, v);
                    outer[i, j] = new Vector3(
                        CenterX + rx * Mathf.Sin(theta) * fold,
                        y,
                        CenterZ + rz * Mathf.Cos(theta) * fold);
                    uvs[i, j] = new Vector2(u, 1f - v);
                }
            }

            // Lining: the outside pushed in by the cloth thickness.
            var inner = new Vector3[columns, rows];
            for (int i = 0; i < columns; i++)
            {
                for (int j = 0; j < rows; j++)
                {
                    Vector3 down = outer[i, Mathf.Min(j + 1, rows - 1)] - outer[i, Mathf.Max(j - 1, 0)];
                    Vector3 around = outer[Mathf.Min(i + 1, columns - 1), j] - outer[Mathf.Max(i - 1, 0), j];
                    Vector3 normal = Vector3.Cross(down, around).normalized;
                    if (Vector3.Dot(normal, Radial(outer[i, j])) < 0f)
                    {
                        normal = -normal;
                    }

                    inner[i, j] = outer[i, j] - normal * spec.Thickness;
                }
            }

            int[,] outerIds = builder.AddGrid(outer, uvs);
            int[,] innerIds = builder.AddGrid(inner, uvs);

            for (int i = 0; i < columns - 1; i++)
            {
                for (int j = 0; j < rows - 1; j++)
                {
                    bool trim = i == 0 || i == columns - 2 || j == rows - 2;
                    Vector3 radial = Radial((outer[i, j] + outer[i + 1, j + 1]) * 0.5f);
                    builder.Quad(trim ? GoldGroup : RedGroup,
                        outerIds[i, j], outerIds[i, j + 1], outerIds[i + 1, j], outerIds[i + 1, j + 1], radial);
                    builder.Quad(trim ? GoldGroup : LiningGroup,
                        innerIds[i, j], innerIds[i, j + 1], innerIds[i + 1, j], innerIds[i + 1, j + 1], -radial);
                }
            }

            // Rims joining the outside to the lining.
            for (int j = 0; j < rows - 1; j++)
            {
                int last = columns - 1;
                builder.Quad(GoldGroup, outerIds[0, j], outerIds[0, j + 1], innerIds[0, j], innerIds[0, j + 1],
                    outer[0, j] - outer[1, j]);
                builder.Quad(GoldGroup, outerIds[last, j], outerIds[last, j + 1], innerIds[last, j], innerIds[last, j + 1],
                    outer[last, j] - outer[last - 1, j]);
            }

            for (int i = 0; i < columns - 1; i++)
            {
                int hem = rows - 1;
                builder.Quad(GoldGroup, outerIds[i, hem], outerIds[i + 1, hem], innerIds[i, hem], innerIds[i + 1, hem],
                    outer[i, hem] - outer[i, hem - 1]);
                builder.Quad(LiningGroup, outerIds[i, 0], outerIds[i + 1, 0], innerIds[i, 0], innerIds[i + 1, 0],
                    outer[i, 0] - outer[i, 1]);
            }
        }

        /// <summary>A point on the outside of a cloth layer, <paramref name="theta"/> radians round from the front.</summary>
        private static Vector3 ClothPoint(ClothSpec spec, float theta, float y, float u)
        {
            float v = Mathf.Clamp01((spec.Top - y) / (spec.Top - spec.Hem(u)));
            float fold = spec.Fold(theta, v);
            return new Vector3(
                CenterX + spec.RadiusX(y, v) * Mathf.Sin(theta) * fold,
                y,
                CenterZ + spec.RadiusZ(y, v) * Mathf.Cos(theta) * fold);
        }

        // ------------------------------------------------------------------------------------------------
        // Gold leaf sprigs low on both front panels
        // ------------------------------------------------------------------------------------------------

        private static void BuildLeafMotifs(MeshBuilder builder, ClothSpec cape)
        {
            // (angle from the stem in degrees, distance up the stem, length, width) per leaf.
            var leaves = new[]
            {
                new Vector4(0f, 0.060f, 0.075f, 0.024f),
                new Vector4(36f, 0.036f, 0.062f, 0.022f),
                new Vector4(-32f, 0.046f, 0.058f, 0.020f),
                new Vector4(70f, 0.008f, 0.055f, 0.020f),
                new Vector4(-68f, 0.016f, 0.050f, 0.018f)
            };

            const float baseY = 0.225f;
            const float inFromEdge = 0.26f;
            float v = Mathf.Clamp01((cape.Top - baseY) / (cape.Top - cape.Hem(0.03f)));

            foreach (int side in new[] { 1, -1 })
            {
                float theta = cape.Gap(v) + inFromEdge;
                if (side < 0) theta = Mathf.PI * 2f - theta;
                float u = side > 0 ? 0.03f : 0.97f;

                const float d = 0.004f;
                Vector3 p = ClothPoint(cape, theta, baseY, u);
                Vector3 up = (ClothPoint(cape, theta, baseY + d, u) - ClothPoint(cape, theta, baseY - d, u)).normalized;
                // "Out" points away from the front opening, towards the side of the body.
                Vector3 outSide = (ClothPoint(cape, theta + side * d, baseY, u) - ClothPoint(cape, theta - side * d, baseY, u)).normalized;
                Vector3 normal = Vector3.Cross(up, outSide).normalized;
                if (Vector3.Dot(normal, Radial(p)) < 0f) normal = -normal;

                // Sprig leans slightly away from the opening, like the reference.
                Vector3 stem = (Mathf.Cos(0.35f) * up + Mathf.Sin(0.35f) * outSide).normalized;
                Vector3 stemSide = Vector3.Cross(normal, stem).normalized * side;

                foreach (Vector4 leaf in leaves)
                {
                    float a = leaf.x * Mathf.Deg2Rad;
                    Vector3 dir = (Mathf.Cos(a) * stem + Mathf.Sin(a) * stemSide).normalized;
                    Vector3 across = Vector3.Cross(normal, dir).normalized;
                    Vector3 root = p + stem * leaf.y + normal * 0.0035f;
                    Ellipsoid(builder, root + dir * (leaf.z * 0.5f), dir * (leaf.z * 0.5f), across * (leaf.w * 0.5f),
                        normal * 0.0025f);
                }
            }
        }

        private static Vector3 Radial(Vector3 p)
        {
            return new Vector3(p.x - CenterX, 0f, p.z - CenterZ);
        }

        // ------------------------------------------------------------------------------------------------
        // Hood (worn down: a thick roll of cloth around the back of the neck, fullest behind the head)
        // ------------------------------------------------------------------------------------------------

        private static void BuildHood(MeshBuilder builder)
        {
            const int along = 72;
            const int around = 20;
            const float start = 0.28f;
            float end = Mathf.PI * 2f - start;

            var points = new Vector3[along + 1, around + 1];
            var uvs = new Vector2[along + 1, around + 1];
            var centres = new Vector3[along + 1];

            for (int k = 0; k <= along; k++)
            {
                float phi = Mathf.Lerp(start, end, k / (float)along);
                float back = (1f - Mathf.Cos(phi)) * 0.5f;    // 0 at the front, 1 at the back
                float rx = 0.170f + 0.010f * back;
                float rz = 0.130f + 0.055f * back;
                var centre = new Vector3(
                    CenterX + rx * Mathf.Sin(phi),
                    0.905f + 0.055f * back * back,
                    CenterZ - 0.01f + rz * Mathf.Cos(phi));
                centres[k] = centre;

                Vector3 outward = Radial(centre).normalized;
                float taper = Mathf.Sqrt(Mathf.Clamp01(Mathf.Min(k, along - k) / (0.07f * along)));
                float radius = (0.024f + 0.030f * Mathf.Pow(back, 1.5f)) * taper;
                float stretch = 1f + 0.45f * back * back;

                for (int m = 0; m <= around; m++)
                {
                    float psi = m / (float)around * Mathf.PI * 2f;
                    points[k, m] = centre + radius * (Mathf.Cos(psi) * outward + Mathf.Sin(psi) * stretch * Vector3.up);
                    uvs[k, m] = new Vector2(k / (float)along, m / (float)around);
                }
            }

            int[,] ids = builder.AddGrid(points, uvs);
            for (int k = 0; k < along; k++)
            {
                for (int m = 0; m < around; m++)
                {
                    Vector3 hint = (points[k, m] + points[k + 1, m + 1]) * 0.5f - (centres[k] + centres[k + 1]) * 0.5f;
                    builder.Quad(RedGroup, ids[k, m], ids[k, m + 1], ids[k + 1, m], ids[k + 1, m + 1], hint);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Brooch: gold disc with a raised rim, six petals and a centre boss
        // ------------------------------------------------------------------------------------------------

        private static void BuildBrooch(MeshBuilder builder)
        {
            // Sit it on the front of the capelet, where its two front edges meet.
            ClothSpec capelet = Capelet();
            float hem = capelet.Hem(0f);
            float v = Mathf.Clamp01((capelet.Top - BroochY) / (capelet.Top - hem));
            float gap = capelet.Gap(v);
            float surfaceZ = CenterZ + capelet.RadiusZ(BroochY, v) * Mathf.Cos(gap);
            var back = new Vector3(CenterX, BroochY, surfaceZ - 0.004f);

            const float r = BroochRadius;
            var profile = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(r, 0f),
                new Vector2(r, 0.010f),
                new Vector2(0.94f * r, 0.016f),
                new Vector2(0.84f * r, 0.016f),
                new Vector2(0.78f * r, 0.012f),
                new Vector2(0f, 0.012f)
            };
            Revolve(builder, back, profile, 40);

            float face = back.z + 0.012f;
            for (int p = 0; p < 6; p++)
            {
                float angle = (p + 0.5f) * Mathf.PI / 3f;
                var dir = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                var tangent = new Vector3(-dir.y, dir.x, 0f);
                Vector3 centre = new Vector3(back.x, back.y, face) + dir * (0.40f * r);
                Ellipsoid(builder, centre, dir * (0.30f * r), tangent * (0.15f * r), Vector3.forward * 0.005f);
            }

            Ellipsoid(builder, new Vector3(back.x, back.y, face), Vector3.right * (0.17f * r), Vector3.up * (0.17f * r),
                Vector3.forward * 0.007f);
        }

        /// <summary>Spins a (radius, depth) profile around the +z axis through <paramref name="origin"/>.</summary>
        private static void Revolve(MeshBuilder builder, Vector3 origin, Vector2[] profile, int segments)
        {
            var points = new Vector3[segments + 1, profile.Length];
            var uvs = new Vector2[segments + 1, profile.Length];
            for (int s = 0; s <= segments; s++)
            {
                float angle = s / (float)segments * Mathf.PI * 2f;
                var dir = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                for (int p = 0; p < profile.Length; p++)
                {
                    points[s, p] = origin + dir * profile[p].x + Vector3.forward * profile[p].y;
                    uvs[s, p] = new Vector2(0.5f + 0.5f * dir.x, 0.5f + 0.5f * dir.y);
                }
            }

            int[,] ids = builder.AddGrid(points, uvs);
            for (int s = 0; s < segments; s++)
            {
                float angle = (s + 0.5f) / segments * Mathf.PI * 2f;
                var dir = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                for (int p = 0; p < profile.Length - 1; p++)
                {
                    Vector2 d = profile[p + 1] - profile[p];
                    Vector3 hint = dir * d.y + Vector3.forward * -d.x;
                    builder.Quad(GoldGroup, ids[s, p], ids[s, p + 1], ids[s + 1, p], ids[s + 1, p + 1], hint);
                }
            }
        }

        private static void Ellipsoid(MeshBuilder builder, Vector3 centre, Vector3 a, Vector3 b, Vector3 c)
        {
            const int longitude = 16;
            const int latitude = 10;
            var points = new Vector3[longitude + 1, latitude + 1];
            var uvs = new Vector2[longitude + 1, latitude + 1];
            for (int i = 0; i <= longitude; i++)
            {
                float lon = i / (float)longitude * Mathf.PI * 2f;
                for (int j = 0; j <= latitude; j++)
                {
                    float lat = Mathf.Lerp(-Mathf.PI * 0.5f, Mathf.PI * 0.5f, j / (float)latitude);
                    points[i, j] = centre + Mathf.Cos(lat) * (Mathf.Cos(lon) * a + Mathf.Sin(lon) * b) + Mathf.Sin(lat) * c;
                    uvs[i, j] = new Vector2(i / (float)longitude, j / (float)latitude);
                }
            }

            int[,] ids = builder.AddGrid(points, uvs);
            for (int i = 0; i < longitude; i++)
            {
                for (int j = 0; j < latitude; j++)
                {
                    Vector3 hint = (points[i, j] + points[i + 1, j + 1]) * 0.5f - centre;
                    builder.Quad(GoldGroup, ids[i, j], ids[i, j + 1], ids[i + 1, j], ids[i + 1, j + 1], hint);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Materials and files
        // ------------------------------------------------------------------------------------------------

        private static readonly Dictionary<string, Color> Colours = new Dictionary<string, Color>
        {
            { RedGroup, new Color(0.50f, 0.075f, 0.07f) },
            { LiningGroup, new Color(0.28f, 0.035f, 0.04f) },
            { GoldGroup, new Color(0.86f, 0.55f, 0.17f) }
        };

        private static Dictionary<string, Material> EnsureMaterials()
        {
            var result = new Dictionary<string, Material>();
            foreach (KeyValuePair<string, Color> pair in Colours)
            {
                string path = MaterialFolder + "/" + pair.Key + ".mat";
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null)
                {
                    material = new Material(Shader.Find("Standard"));
                    AssetDatabase.CreateAsset(material, path);
                }

                material.color = pair.Value;
                bool gold = pair.Key == GoldGroup;
                material.SetFloat("_Metallic", gold ? 0.35f : 0f);
                material.SetFloat("_Glossiness", gold ? 0.45f : 0.12f);
                EditorUtility.SetDirty(material);
                result[pair.Key] = material;
            }

            AssetDatabase.SaveAssets();
            return result;
        }

        private static string BuildMtl()
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, Color> pair in Colours)
            {
                sb.AppendLine("newmtl " + pair.Key);
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "Kd {0:F4} {1:F4} {2:F4}", pair.Value.r, pair.Value.g, pair.Value.b));
                sb.AppendLine("Ka 0 0 0");
                sb.AppendLine("Ks 0.05 0.05 0.05");
                sb.AppendLine("d 1");
                sb.AppendLine("illum 2");
                sb.AppendLine();
            }

            return sb.ToString();
        }

        private static string Describe(string path, MeshBuilder builder)
        {
            var prop = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var report = new StringBuilder();
            report.AppendFormat("Wrote {0}: {1} vertices, {2} triangles.", path, builder.VertexCount, builder.TriangleCount);
            if (prop == null)
            {
                return report.ToString();
            }

            foreach (MeshFilter filter in prop.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                Vector3[] vertices = mesh.vertices;
                Vector3[] normals = mesh.normals;
                int front = 0;
                for (int i = 1; i < vertices.Length; i++)
                {
                    if (vertices[i].z > vertices[front].z) front = i;
                }

                var renderer = filter.GetComponent<MeshRenderer>();
                report.AppendFormat(" Mesh '{0}' bounds {1}, front-most normal {2} (should point +z), materials [{3}].",
                    mesh.name, mesh.bounds, normals.Length > front ? normals[front].ToString("F2") : "none",
                    renderer != null ? string.Join(", ", renderer.sharedMaterials.Select(m => m != null ? m.name : "null")) : "");
            }

            return report.ToString();
        }

        private static float Sq(float x)
        {
            return x * x;
        }

        private sealed class MeshBuilder
        {
            private readonly List<Vector3> _vertices = new List<Vector3>();
            private readonly List<Vector2> _uvs = new List<Vector2>();
            private readonly Dictionary<string, List<int>> _groups = new Dictionary<string, List<int>>();

            public int VertexCount { get { return _vertices.Count; } }
            public int TriangleCount { get { return _groups.Values.Sum(g => g.Count) / 3; } }

            public int[,] AddGrid(Vector3[,] points, Vector2[,] uvs)
            {
                int w = points.GetLength(0);
                int h = points.GetLength(1);
                var ids = new int[w, h];
                for (int i = 0; i < w; i++)
                {
                    for (int j = 0; j < h; j++)
                    {
                        _vertices.Add(points[i, j]);
                        _uvs.Add(uvs[i, j]);
                        ids[i, j] = _vertices.Count - 1;
                    }
                }

                return ids;
            }

            /// <summary>Adds a quad (a b on one row, c d on the next) facing towards <paramref name="outward"/>.</summary>
            public void Quad(string group, int a, int b, int c, int d, Vector3 outward)
            {
                Triangle(group, a, b, c, outward);
                Triangle(group, c, b, d, outward);
            }

            private void Triangle(string group, int a, int b, int c, Vector3 outward)
            {
                Vector3 normal = Vector3.Cross(_vertices[b] - _vertices[a], _vertices[c] - _vertices[a]);
                if (normal.sqrMagnitude < 1e-16f)
                {
                    return;
                }

                if (Vector3.Dot(normal, outward) < 0f)
                {
                    int swap = b;
                    b = c;
                    c = swap;
                }

                List<int> list;
                if (!_groups.TryGetValue(group, out list))
                {
                    _groups[group] = list = new List<int>();
                }

                list.Add(a);
                list.Add(b);
                list.Add(c);
            }

            public string ToObj(string objectName, string mtlFile, Matrix4x4 transform, bool reverseWinding)
            {
                var sb = new StringBuilder();
                sb.AppendLine("# " + objectName + " - generated by RedHoodedCapeGenerator.cs");
                sb.AppendLine("mtllib " + mtlFile);
                sb.AppendLine("o " + objectName);
                foreach (Vector3 local in _vertices)
                {
                    Vector3 v = transform.MultiplyPoint3x4(local);
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "v {0:F5} {1:F5} {2:F5}", -v.x, v.y, v.z));
                }

                foreach (Vector2 uv in _uvs)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vt {0:F5} {1:F5}", uv.x, uv.y));
                }

                foreach (KeyValuePair<string, List<int>> group in _groups)
                {
                    sb.AppendLine("usemtl " + group.Key);
                    List<int> t = group.Value;
                    for (int i = 0; i < t.Count; i += 3)
                    {
                        int a = t[i] + 1;
                        int b = (reverseWinding ? t[i + 2] : t[i + 1]) + 1;
                        int c = (reverseWinding ? t[i + 1] : t[i + 2]) + 1;
                        sb.AppendLine(string.Format("f {0}/{0} {1}/{1} {2}/{2}", a, b, c));
                    }
                }

                return sb.ToString();
            }
        }
    }
}
