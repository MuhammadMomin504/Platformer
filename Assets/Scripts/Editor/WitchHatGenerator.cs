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
    /// Builds the purple witch hat (Assets/Art/Characters/Witch Hat.png) procedurally: a floppy, wavy brim with a
    /// gold rim, a crooked crown that bends over at the tip, a gold band with a crescent moon, and small gold stars
    /// over the fabric. It is written as an OBJ into the auto-skin drop folder, set to Rigid so the whole hat
    /// follows the head bone.
    /// The ring and star hanging from the tip are a separate model (<see cref="PendantObjPath"/>) whose origin is
    /// the hanging point, so it can be worn as a rigid prop on the head with a <see cref="PendulumSwing"/> and
    /// swing as the character moves. <see cref="PendantPivot"/> is where that point is on the base character.
    /// The hat is modelled in the base character's own space (+z is the front, y is up, the head's crown is at
    /// y ~1.31), sized so the crown fits over the head and the boy's hair.
    /// </summary>
    public static class WitchHatGenerator
    {
        private const string ObjPath = CharacterCustomisationPotionRushAutoSkinner.DropFolderPath + "/WitchHat.obj";
        public const string PendantObjPath = "Assets/Art/Characters/WitchHat/WitchHatStar.obj";
        private const string MtlFileName = "WitchHat.mtl";
        private const string MaterialFolder = "Assets/Art/Characters/Potion Rush Material";

        private const string PurpleGroup = "WitchHat_Purple";
        private const string LiningGroup = "WitchHat_Lining";
        private const string GoldGroup = "WitchHat_Gold";

        // Where the hat sits, measured from character_animations_01 in its default pose.
        private const float CenterX = 0.007f;
        private const float CenterZ = -0.01f;
        private const float BrimY = 1.24f;
        private const float TiltDegrees = 9f;          // front of the hat raised, so the brim stays above the eyes

        // Shape, in the hat's own space (origin at the centre of the crown's base, y up, +z front).
        private const float CrownRadius = 0.31f;       // wide enough for the head and hair underneath
        private const float CrownLength = 0.80f;       // measured along the bending centre line
        private const float BendStart = 0.30f;         // fraction of the length that rises straight up
        private const float BendDegrees = 130f;        // the tip ends up pointing down and outwards
        private const float BrimRadius = 0.53f;
        private const float BrimThickness = 0.012f;
        private const float BandBottom = 0.0f;
        private const float BandTop = 0.076f;
        private const float CrescentAngle = 20f * Mathf.Deg2Rad;

        /// <summary>The direction the crown bends towards: the character's right and back.</summary>
        private static readonly Vector3 BendDirection = new Vector3(0.7f, 0f, -0.7f).normalized;
        private static readonly Vector3 Side = Vector3.Cross(Vector3.up, BendDirection).normalized;

        /// <summary>Unity mirrors X when it imports an OBJ, so faces are written reversed to keep them facing out.</summary>
        private const bool ReverseWindingOnExport = true;

        [MenuItem("Tools/Character Props/Generate Witch Hat")]
        public static void GenerateFromMenu()
        {
            Debug.Log("[Witch Hat] " + Execute());
        }

        private static Matrix4x4 HatToCharacter
        {
            get { return Matrix4x4.TRS(new Vector3(CenterX, BrimY, CenterZ), Quaternion.Euler(-TiltDegrees, 0f, 0f), Vector3.one); }
        }

        /// <summary>The point the ring and star hang from, in the base character's space.</summary>
        public static Vector3 PendantPivot()
        {
            return HatToCharacter.MultiplyPoint3x4(PendantAttachPoint(new Spine(400)));
        }

        public static string Execute()
        {
            var spine = new Spine(400);
            var hat = new MeshBuilder();
            BuildBrim(hat);
            BuildCrown(hat, spine);
            BuildBand(hat);
            BuildCrescent(hat);
            BuildFabricStars(hat, spine);

            var pendant = new MeshBuilder();
            BuildPendant(pendant);

            string folder = Path.GetDirectoryName(Path.GetFullPath(ObjPath));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.GetFullPath(ObjPath), hat.ToObj("WitchHat", MtlFileName, HatToCharacter, ReverseWindingOnExport));
            File.WriteAllText(Path.Combine(folder, MtlFileName), BuildMtl());

            string pendantFolder = Path.GetDirectoryName(Path.GetFullPath(PendantObjPath));
            Directory.CreateDirectory(pendantFolder);
            File.WriteAllText(Path.GetFullPath(PendantObjPath), pendant.ToObj("WitchHatStar", MtlFileName, Matrix4x4.identity, ReverseWindingOnExport));
            File.WriteAllText(Path.Combine(pendantFolder, MtlFileName), BuildMtl());

            Dictionary<string, Material> materials = EnsureMaterials();
            string error = Import(ObjPath, materials, new AutoSkinSettings { Mode = AutoSkinMode.Rigid }) ??
                           Import(PendantObjPath, materials, null);
            if (error != null)
            {
                return error;
            }

            return Describe(ObjPath, hat) + "\n" + Describe(PendantObjPath, pendant) +
                   string.Format("\nPendant hangs from {0} on the base character.", PendantPivot().ToString("F4"));
        }

        /// <summary>
        /// Imports the written OBJ with calculated normals and the hat materials, and stores the auto-skin settings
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

            if (settings != null)
            {
                // Keep a placement adjusted by hand in the Character Customisation tool.
                AutoSkinSettings previous = CharacterCustomisationPotionRushAutoSkinner.LoadSettings(AssetDatabase.LoadAssetAtPath<GameObject>(path));
                settings.Position = previous.Position;
                settings.Rotation = previous.Rotation;
                settings.Scale = previous.Scale;
                importer.userData = CharacterCustomisationPotionRushAutoSkinner.UserDataPrefix + JsonUtility.ToJson(settings);
            }

            importer.SaveAndReimport();
            return null;
        }

        // ------------------------------------------------------------------------------------------------
        // Brim: a wide, floppy ring that waves up and down, with a gold rolled rim
        // ------------------------------------------------------------------------------------------------

        private static float BrimOuterRadius(float theta)
        {
            return BrimRadius * (1f + 0.035f * Mathf.Sin(2f * theta + 0.5f));
        }

        /// <summary>Height of the brim's top at angle <paramref name="theta"/> (0 = front) and <paramref name="s"/> (0 crown .. 1 edge).</summary>
        private static float BrimHeight(float theta, float s)
        {
            float waves = 0.040f * Mathf.Sin(3f * theta + 1.2f) + 0.018f * Mathf.Sin(5f * theta + 0.3f) + 0.012f * Mathf.Cos(theta);
            return -0.055f * Mathf.Pow(s, 1.6f) + s * s * waves;
        }

        private static Vector3 BrimPoint(float theta, float s)
        {
            float r = Mathf.Lerp(CrownRadius - 0.012f, BrimOuterRadius(theta), s);
            return new Vector3(r * Mathf.Sin(theta), BrimHeight(theta, s), r * Mathf.Cos(theta));
        }

        private static Vector3 BrimNormal(float theta, float s)
        {
            const float d = 0.002f;
            Vector3 alongS = BrimPoint(theta, Mathf.Min(1f, s + d)) - BrimPoint(theta, Mathf.Max(0f, s - d));
            Vector3 around = BrimPoint(theta + d, s) - BrimPoint(theta - d, s);
            Vector3 n = UnitCross(alongS, around);
            return n.y < 0f ? -n : n;
        }

        private static void BuildBrim(MeshBuilder builder)
        {
            const int columns = 120;
            const int rows = 16;
            var top = new Vector3[columns + 1, rows + 1];
            var bottom = new Vector3[columns + 1, rows + 1];
            var uvs = new Vector2[columns + 1, rows + 1];
            for (int i = 0; i <= columns; i++)
            {
                float theta = i / (float)columns * Mathf.PI * 2f;
                for (int j = 0; j <= rows; j++)
                {
                    float s = j / (float)rows;
                    top[i, j] = BrimPoint(theta, s);
                    bottom[i, j] = top[i, j] - BrimNormal(theta, s) * BrimThickness;
                    uvs[i, j] = new Vector2(i / (float)columns, s);
                }
            }

            int[,] topIds = builder.AddGrid(top, uvs);
            int[,] bottomIds = builder.AddGrid(bottom, uvs);
            for (int i = 0; i < columns; i++)
            {
                for (int j = 0; j < rows; j++)
                {
                    builder.Quad(PurpleGroup, topIds[i, j], topIds[i, j + 1], topIds[i + 1, j], topIds[i + 1, j + 1], Vector3.up);
                    builder.Quad(LiningGroup, bottomIds[i, j], bottomIds[i, j + 1], bottomIds[i + 1, j], bottomIds[i + 1, j + 1], Vector3.down);
                }

                Vector3 radial = Radial(top[i, rows] + top[i + 1, rows]);
                builder.Quad(GoldGroup, topIds[i, rows], bottomIds[i, rows], topIds[i + 1, rows], bottomIds[i + 1, rows], radial);
                builder.Quad(LiningGroup, topIds[i, 0], bottomIds[i, 0], topIds[i + 1, 0], bottomIds[i + 1, 0], -radial);
            }

            // Gold rolled rim around the edge.
            const int segments = 10;
            const float rimRadius = 0.0085f;
            var rim = new Vector3[columns + 1, segments + 1];
            var rimUv = new Vector2[columns + 1, segments + 1];
            var rimCentres = new Vector3[columns + 1];
            for (int i = 0; i <= columns; i++)
            {
                float theta = i / (float)columns * Mathf.PI * 2f;
                Vector3 radial = new Vector3(Mathf.Sin(theta), 0f, Mathf.Cos(theta));
                Vector3 up = BrimNormal(theta, 1f);
                Vector3 centre = (top[i, rows] + bottom[i, rows]) * 0.5f + radial * 0.003f;
                rimCentres[i] = centre;
                for (int k = 0; k <= segments; k++)
                {
                    float a = k / (float)segments * Mathf.PI * 2f;
                    rim[i, k] = centre + rimRadius * (Mathf.Cos(a) * radial + Mathf.Sin(a) * up);
                    rimUv[i, k] = new Vector2(i / (float)columns, k / (float)segments);
                }
            }

            int[,] rimIds = builder.AddGrid(rim, rimUv);
            for (int i = 0; i < columns; i++)
            {
                for (int k = 0; k < segments; k++)
                {
                    Vector3 hint = (rim[i, k] + rim[i + 1, k + 1]) * 0.5f - (rimCentres[i] + rimCentres[i + 1]) * 0.5f;
                    builder.Quad(GoldGroup, rimIds[i, k], rimIds[i, k + 1], rimIds[i + 1, k], rimIds[i + 1, k + 1], hint);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Crown: a cone swept along a centre line that rises, then bends over so the tip flops down
        // ------------------------------------------------------------------------------------------------

        private sealed class Spine
        {
            private readonly Vector3[] _points;
            private readonly Vector3[] _tangents;

            public Spine(int samples)
            {
                _points = new Vector3[samples + 1];
                _tangents = new Vector3[samples + 1];
                Vector3 p = new Vector3(0f, -0.01f, 0f);
                float step = CrownLength / samples;
                for (int k = 0; k <= samples; k++)
                {
                    float t = k / (float)samples;
                    Vector3 tangent = Tangent(t);
                    _points[k] = p;
                    _tangents[k] = tangent;
                    p += tangent * step;
                }
            }

            private static float BendAngle(float t)
            {
                return t < BendStart ? 0f : BendDegrees * Mathf.Deg2Rad * Mathf.Pow((t - BendStart) / (1f - BendStart), 1.8f);
            }

            private static Vector3 Tangent(float t)
            {
                float phi = BendAngle(t);
                return Mathf.Cos(phi) * Vector3.up + Mathf.Sin(phi) * BendDirection;
            }

            /// <summary>Point, tangent and in-plane normal (pointing away from the bend's inside) at <paramref name="t"/>.</summary>
            public void Sample(float t, out Vector3 point, out Vector3 tangent, out Vector3 normal)
            {
                float f = Mathf.Clamp01(t) * (_points.Length - 1);
                int k = Mathf.Min((int)f, _points.Length - 2);
                float w = f - k;
                point = Vector3.Lerp(_points[k], _points[k + 1], w);
                tangent = Vector3.Lerp(_tangents[k], _tangents[k + 1], w).normalized;
                float phi = BendAngle(t);
                normal = -Mathf.Sin(phi) * Vector3.up + Mathf.Cos(phi) * BendDirection;
            }
        }

        private static float CrownProfile(float t)
        {
            return CrownRadius * (1f - 0.92f * Mathf.Pow(Mathf.Clamp01(t), 0.9f));
        }

        /// <summary>Soft folds in the fabric, none at the base (so it meets the brim) or the tip.</summary>
        private static float Wrinkle(float t, float psi)
        {
            float middle = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t));
            return 1f + 0.07f * middle * Mathf.Sin(4f * psi + 7f * t) + 0.04f * middle * middle * Mathf.Sin(2f * psi - 3f * t);
        }

        private static Vector3 CrownPoint(Spine spine, float t, float psi, float inset = 0f)
        {
            Vector3 p, tangent, normal;
            spine.Sample(t, out p, out tangent, out normal);
            float r = CrownProfile(t) * Wrinkle(t, psi) - inset;
            return p + r * (Mathf.Cos(psi) * normal + Mathf.Sin(psi) * Side);
        }

        private static void BuildCrown(MeshBuilder builder, Spine spine)
        {
            const int along = 90;
            const int around = 64;
            const float lining = 0.008f;
            var outer = new Vector3[along + 1, around + 1];
            var inner = new Vector3[along + 1, around + 1];
            var uvs = new Vector2[along + 1, around + 1];
            var centres = new Vector3[along + 1];
            for (int k = 0; k <= along; k++)
            {
                float t = k / (float)along;
                Vector3 p, tangent, normal;
                spine.Sample(t, out p, out tangent, out normal);
                centres[k] = p;
                for (int m = 0; m <= around; m++)
                {
                    float psi = m / (float)around * Mathf.PI * 2f;
                    outer[k, m] = CrownPoint(spine, t, psi);
                    inner[k, m] = CrownPoint(spine, t, psi, Mathf.Min(lining, CrownProfile(t) * 0.4f));
                    uvs[k, m] = new Vector2(m / (float)around, t);
                }
            }

            int[,] outerIds = builder.AddGrid(outer, uvs);
            int[,] innerIds = builder.AddGrid(inner, uvs);
            for (int k = 0; k < along; k++)
            {
                for (int m = 0; m < around; m++)
                {
                    Vector3 hint = (outer[k, m] + outer[k + 1, m + 1]) * 0.5f - (centres[k] + centres[k + 1]) * 0.5f;
                    builder.Quad(PurpleGroup, outerIds[k, m], outerIds[k, m + 1], outerIds[k + 1, m], outerIds[k + 1, m + 1], hint);
                    builder.Quad(LiningGroup, innerIds[k, m], innerIds[k, m + 1], innerIds[k + 1, m], innerIds[k + 1, m + 1], -hint);
                }
            }

            for (int m = 0; m < around; m++)
            {
                builder.Quad(LiningGroup, outerIds[0, m], innerIds[0, m], outerIds[0, m + 1], innerIds[0, m + 1], Vector3.down);
            }

            // Rounded tip, where the ring hangs.
            Vector3 tip, tipTangent, tipNormal;
            spine.Sample(1f, out tip, out tipTangent, out tipNormal);
            float tipRadius = CrownProfile(1f) * 1.05f;
            Ellipsoid(builder, PurpleGroup, tip, tipNormal * tipRadius, Side * tipRadius, tipTangent * tipRadius);
        }

        // ------------------------------------------------------------------------------------------------
        // Band: gold borders with a purple inset carrying gold scrolls
        // ------------------------------------------------------------------------------------------------

        private static float BandRadius(float h)
        {
            float t = (h + 0.01f) / CrownLength;
            return CrownProfile(t) * 1.03f + 0.006f;
        }

        private static void BuildBand(MeshBuilder builder)
        {
            const int around = 96;
            const float inset = 0.004f;
            const float border = 0.015f;
            // (height, extra inset, group of the strip that starts here)
            var rings = new[]
            {
                new { h = BandBottom, inset = 0f, group = GoldGroup },
                new { h = BandBottom + border, inset = 0f, group = GoldGroup },
                new { h = BandBottom + border, inset = inset, group = PurpleGroup },
                new { h = BandTop - border, inset = inset, group = GoldGroup },
                new { h = BandTop - border, inset = 0f, group = GoldGroup },
                new { h = BandTop, inset = 0f, group = GoldGroup },
                new { h = BandTop, inset = BandRadius(BandTop) - CrownProfile((BandTop + 0.01f) / CrownLength) + 0.004f, group = GoldGroup },
            };

            var points = new Vector3[around + 1, rings.Length];
            var uvs = new Vector2[around + 1, rings.Length];
            for (int i = 0; i <= around; i++)
            {
                float psi = i / (float)around * Mathf.PI * 2f;
                for (int r = 0; r < rings.Length; r++)
                {
                    float radius = BandRadius(rings[r].h) - rings[r].inset;
                    points[i, r] = new Vector3(radius * Mathf.Sin(psi), rings[r].h, radius * Mathf.Cos(psi));
                    uvs[i, r] = new Vector2(i / (float)around, r / (rings.Length - 1f));
                }
            }

            int[,] ids = builder.AddGrid(points, uvs);
            for (int i = 0; i < around; i++)
            {
                for (int r = 0; r < rings.Length - 1; r++)
                {
                    Vector3 a = points[i, r], b = points[i, r + 1];
                    Vector3 radial = Radial(a + points[i + 1, r]);
                    // Ledges face up or down, walls face outwards.
                    Vector3 hint = Mathf.Abs(b.y - a.y) < 1e-5f
                        ? (r == 1 || r == rings.Length - 2 ? Vector3.up : Vector3.down)
                        : radial;
                    builder.Quad(rings[r].group, ids[i, r], ids[i, r + 1], ids[i + 1, r], ids[i + 1, r + 1], hint);
                }
            }

            // Scrolls on the purple inset: pairs of gold commas, leaving the front free for the crescent.
            float middle = (BandBottom + BandTop) * 0.5f;
            for (int n = 0; n < 16; n++)
            {
                float psi = n / 16f * Mathf.PI * 2f + Mathf.PI / 16f;
                if (Mathf.Abs(Mathf.DeltaAngle(psi * Mathf.Rad2Deg, CrescentAngle * Mathf.Rad2Deg)) < 32f)
                {
                    continue;
                }

                Vector3 radial = new Vector3(Mathf.Sin(psi), 0f, Mathf.Cos(psi));
                Vector3 tangent = new Vector3(Mathf.Cos(psi), 0f, -Mathf.Sin(psi));
                Vector3 surface = radial * (BandRadius(middle) - inset) + Vector3.up * middle;
                foreach (int side in new[] { -1, 1 })
                {
                    Vector3 dir = (Vector3.up * 0.75f + tangent * (0.66f * side)).normalized;
                    Vector3 across = Vector3.Cross(radial, dir).normalized;
                    Vector3 centre = surface + tangent * (0.011f * side) + radial * 0.0015f;
                    Ellipsoid(builder, GoldGroup, centre, dir * 0.011f, across * 0.0045f, radial * 0.0028f);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Crescent moon standing on the front of the band
        // ------------------------------------------------------------------------------------------------

        private static void BuildCrescent(MeshBuilder builder)
        {
            const int steps = 40;
            const float outerRadius = 0.085f;
            const float width = 0.038f;
            const float maxAngle = 140f * Mathf.Deg2Rad;
            const float roll = 20f * Mathf.Deg2Rad;
            const float centreHeight = 0.068f;

            Vector3 radial = new Vector3(Mathf.Sin(CrescentAngle), 0f, Mathf.Cos(CrescentAngle));
            Vector3 tangent = new Vector3(Mathf.Cos(CrescentAngle), 0f, -Mathf.Sin(CrescentAngle));
            Vector3 origin = radial * (BandRadius(BandTop * 0.5f) - 0.003f) + Vector3.up * centreHeight;

            Func<Vector2, float, Vector3> place = (uv, depth) =>
            {
                float u = uv.x * Mathf.Cos(roll) - uv.y * Mathf.Sin(roll);
                float v = uv.x * Mathf.Sin(roll) + uv.y * Mathf.Cos(roll);
                return origin + tangent * u + Vector3.up * v + radial * depth;
            };

            // Rows across the crescent: back outer, front outer, ridge, front inner, back inner.
            var rows = new[] { new { f = 0f, d = 0f }, new { f = 0f, d = 0.006f }, new { f = 0.5f, d = 0.013f }, new { f = 1f, d = 0.006f }, new { f = 1f, d = 0f } };
            var points = new Vector3[steps + 1, rows.Length + 1];
            var uvs = new Vector2[steps + 1, rows.Length + 1];
            for (int k = 0; k <= steps; k++)
            {
                float a = Mathf.Lerp(-1f, 1f, k / (float)steps);
                float beta = Mathf.PI + a * maxAngle;
                var dir = new Vector2(Mathf.Cos(beta), Mathf.Sin(beta));
                float w = width * (1f - a * a);
                for (int r = 0; r < rows.Length; r++)
                {
                    points[k, r] = place(dir * (outerRadius - w * rows[r].f), rows[r].d);
                    uvs[k, r] = new Vector2(k / (float)steps, r / (float)rows.Length);
                }

                points[k, rows.Length] = points[k, 0];   // close the loop back to the start
                uvs[k, rows.Length] = new Vector2(k / (float)steps, 1f);
            }

            int[,] ids = builder.AddGrid(points, uvs);
            for (int k = 0; k < steps; k++)
            {
                for (int r = 0; r < rows.Length; r++)
                {
                    Vector3 mid = (points[k, r] + points[k + 1, r + 1]) * 0.5f;
                    Vector3 fromCircleCentre = Vector3.ProjectOnPlane(mid - origin, radial);
                    Vector3 hint;
                    switch (r)
                    {
                        case 0: hint = fromCircleCentre; break;              // outer edge
                        case 3: hint = -fromCircleCentre; break;             // inner (hollow) edge
                        case 4: hint = -radial; break;                       // back, against the hat
                        default: hint = radial; break;                       // front faces
                    }

                    builder.Quad(GoldGroup, ids[k, r], ids[k, r + 1], ids[k + 1, r], ids[k + 1, r + 1], hint);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Ring and four-pointed star hanging from the tip (a separate model that swings)
        // ------------------------------------------------------------------------------------------------

        /// <summary>The top of the ring, just past the crown's tip, in the hat's own space.</summary>
        private static Vector3 PendantAttachPoint(Spine spine)
        {
            Vector3 tip, tangent, normal;
            spine.Sample(1f, out tip, out tangent, out normal);
            return tip + tangent * (CrownProfile(1f) * 0.8f);
        }

        /// <summary>
        /// The ring and star, built around their hanging point (the origin) with the character's axes, so the
        /// model's -y is straight down when the character stands upright.
        /// </summary>
        private static void BuildPendant(MeshBuilder builder)
        {
            const float ringRadius = 0.022f;
            const float tube = 0.0055f;
            Vector3 ringCentre = Vector3.down * ringRadius;
            Torus(builder, ringCentre, Vector3.up, BendDirection, ringRadius, tube);

            Vector3 starCentre = ringCentre + Vector3.down * (ringRadius + 0.046f);
            FacetedStar(builder, starCentre, Vector3.up, BendDirection, Side, 0.05f, 0.036f, 0.012f, 0.014f);
        }

        private static void Torus(MeshBuilder builder, Vector3 centre, Vector3 a, Vector3 b, float radius, float tube)
        {
            const int around = 32;
            const int segments = 10;
            Vector3 axis = Vector3.Cross(a, b).normalized;
            var points = new Vector3[around + 1, segments + 1];
            var uvs = new Vector2[around + 1, segments + 1];
            var rings = new Vector3[around + 1];
            for (int i = 0; i <= around; i++)
            {
                float u = i / (float)around * Mathf.PI * 2f;
                Vector3 dir = Mathf.Cos(u) * a + Mathf.Sin(u) * b;
                rings[i] = centre + dir * radius;
                for (int k = 0; k <= segments; k++)
                {
                    float v = k / (float)segments * Mathf.PI * 2f;
                    points[i, k] = rings[i] + tube * (Mathf.Cos(v) * dir + Mathf.Sin(v) * axis);
                    uvs[i, k] = new Vector2(i / (float)around, k / (float)segments);
                }
            }

            int[,] ids = builder.AddGrid(points, uvs);
            for (int i = 0; i < around; i++)
            {
                for (int k = 0; k < segments; k++)
                {
                    Vector3 hint = (points[i, k] + points[i + 1, k + 1]) * 0.5f - (rings[i] + rings[i + 1]) * 0.5f;
                    builder.Quad(GoldGroup, ids[i, k], ids[i, k + 1], ids[i + 1, k], ids[i + 1, k + 1], hint);
                }
            }
        }

        /// <summary>A four-pointed star, bulging to a point on both faces like a cut gem.</summary>
        private static void FacetedStar(MeshBuilder builder, Vector3 centre, Vector3 up, Vector3 right, Vector3 normal,
            float tall, float wide, float waist, float depth)
        {
            var outline = new List<Vector3>();
            for (int p = 0; p < 8; p++)
            {
                float angle = p * Mathf.PI / 4f;
                float r = p % 2 == 1 ? waist : (p % 4 == 0 ? tall : wide);
                outline.Add(centre + r * (Mathf.Cos(angle) * up + Mathf.Sin(angle) * right));
            }

            foreach (int face in new[] { 1, -1 })
            {
                int apex = builder.AddPoint(centre + normal * (depth * face), new Vector2(0.5f, 0.5f));
                int[] ring = outline.Select(p => builder.AddPoint(p, new Vector2(0.5f, 0.5f))).ToArray();
                for (int p = 0; p < 8; p++)
                {
                    builder.Triangle(GoldGroup, apex, ring[p], ring[(p + 1) % 8], normal * face);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Little gold stars scattered over the fabric
        // ------------------------------------------------------------------------------------------------

        private static void BuildFabricStars(MeshBuilder builder, Spine spine)
        {
            var random = new System.Random(11);
            Func<float, float, float> range = (a, b) => a + (float)random.NextDouble() * (b - a);

            for (int n = 0; n < 26; n++)
            {
                float t = range(0.14f, 0.82f);
                float psi = range(0f, Mathf.PI * 2f);
                const float d = 0.003f;
                Vector3 p = CrownPoint(spine, t, psi);
                Vector3 alongT = CrownPoint(spine, t + d, psi) - CrownPoint(spine, t - d, psi);
                Vector3 around = CrownPoint(spine, t, psi + d) - CrownPoint(spine, t, psi - d);
                Vector3 normal = UnitCross(alongT, around);
                Vector3 centre, tangent, inPlane;
                spine.Sample(t, out centre, out tangent, out inPlane);
                if (Vector3.Dot(normal, p - centre) < 0f) normal = -normal;
                float size = range(0.012f, 0.026f) * (1f - 0.45f * t);
                FlatStar(builder, p + normal * 0.0015f, normal, alongT.normalized, range(0f, 1f), size);
            }

            for (int n = 0; n < 18; n++)
            {
                float theta = range(0f, Mathf.PI * 2f);
                float s = range(0.25f, 0.85f);
                Vector3 normal = BrimNormal(theta, s);
                Vector3 radial = new Vector3(Mathf.Sin(theta), 0f, Mathf.Cos(theta));
                FlatStar(builder, BrimPoint(theta, s) + normal * 0.0015f, normal, radial, range(0f, 1f), range(0.012f, 0.024f));
            }
        }

        private static void FlatStar(MeshBuilder builder, Vector3 centre, Vector3 normal, Vector3 hint, float spin, float size)
        {
            Vector3 a = Vector3.ProjectOnPlane(hint, normal).normalized;
            Vector3 b = Vector3.Cross(normal, a).normalized;
            float rotate = spin * Mathf.PI * 0.5f;
            int middle = builder.AddPoint(centre + normal * 0.002f, new Vector2(0.5f, 0.5f));
            var ring = new int[8];
            for (int p = 0; p < 8; p++)
            {
                float angle = rotate + p * Mathf.PI / 4f;
                float r = p % 2 == 0 ? size : size * 0.28f;
                ring[p] = builder.AddPoint(centre + r * (Mathf.Cos(angle) * a + Mathf.Sin(angle) * b), new Vector2(0.5f, 0.5f));
            }

            for (int p = 0; p < 8; p++)
            {
                builder.Triangle(GoldGroup, middle, ring[p], ring[(p + 1) % 8], normal);
            }
        }

        // ------------------------------------------------------------------------------------------------
        // Helpers, materials and files
        // ------------------------------------------------------------------------------------------------

        private static Vector3 Radial(Vector3 p)
        {
            return new Vector3(p.x, 0f, p.z);
        }

        /// <summary>
        /// Unit normal of two short surface tangents. Normalising first matters: Unity's <c>normalized</c> returns
        /// zero for vectors shorter than 1e-5, and the cross product of two millimetre-long tangents is far smaller.
        /// </summary>
        private static Vector3 UnitCross(Vector3 a, Vector3 b)
        {
            return Vector3.Cross(a / a.magnitude, b / b.magnitude).normalized;
        }

        private static void Ellipsoid(MeshBuilder builder, string group, Vector3 centre, Vector3 a, Vector3 b, Vector3 c)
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
                    builder.Quad(group, ids[i, j], ids[i, j + 1], ids[i + 1, j], ids[i + 1, j + 1], hint);
                }
            }
        }

        private static readonly Dictionary<string, Color> Colours = new Dictionary<string, Color>
        {
            { PurpleGroup, new Color(0.30f, 0.12f, 0.52f) },
            { LiningGroup, new Color(0.14f, 0.05f, 0.25f) },
            { GoldGroup, new Color(0.95f, 0.66f, 0.22f) }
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
                material.SetFloat("_Metallic", gold ? 0.4f : 0f);
                material.SetFloat("_Glossiness", gold ? 0.5f : 0.15f);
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
                var renderer = filter.GetComponent<MeshRenderer>();
                report.AppendFormat(" Mesh '{0}' bounds {1}, materials [{2}].", filter.sharedMesh.name, filter.sharedMesh.bounds,
                    renderer != null ? string.Join(", ", renderer.sharedMaterials.Select(m => m != null ? m.name : "null")) : "");
            }

            return report.ToString();
        }

        private sealed class MeshBuilder
        {
            private readonly List<Vector3> _vertices = new List<Vector3>();
            private readonly List<Vector2> _uvs = new List<Vector2>();
            private readonly Dictionary<string, List<int>> _groups = new Dictionary<string, List<int>>();

            public int VertexCount { get { return _vertices.Count; } }
            public int TriangleCount { get { return _groups.Values.Sum(g => g.Count) / 3; } }

            public int AddPoint(Vector3 point, Vector2 uv)
            {
                _vertices.Add(point);
                _uvs.Add(uv);
                return _vertices.Count - 1;
            }

            public int[,] AddGrid(Vector3[,] points, Vector2[,] uvs)
            {
                int w = points.GetLength(0);
                int h = points.GetLength(1);
                var ids = new int[w, h];
                for (int i = 0; i < w; i++)
                {
                    for (int j = 0; j < h; j++)
                    {
                        ids[i, j] = AddPoint(points[i, j], uvs[i, j]);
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

            public void Triangle(string group, int a, int b, int c, Vector3 outward)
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
                sb.AppendLine("# " + objectName + " - generated by WitchHatGenerator.cs");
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
