using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace CharacterCustomisationPotionRush
{
    /// <summary>
    /// How the bone weights of an auto-skinned prop are shaped once they are copied from the body.
    /// </summary>
    public enum AutoSkinMode
    {
        /// <summary>Blended weights copied from the body. Bends like cloth: capes, robes, scarves, gloves.</summary>
        Smooth,

        /// <summary>The whole prop follows one bone. Never bends: helmets, glasses, swords.</summary>
        Rigid,

        /// <summary>Every separate piece of the mesh follows its own bone: belts with pouches, armour plates.</summary>
        RigidPerPiece
    }

    /// <summary>
    /// Per-prop bake settings. Stored as JSON in the prop FBX's importer user data, so they travel with the
    /// file and a re-import bakes the prop the same way again.
    /// </summary>
    [Serializable]
    public class AutoSkinSettings
    {
        public AutoSkinMode Mode = AutoSkinMode.Smooth;

        /// <summary>Bones that may move one vertex (1-4).</summary>
        public int MaxInfluences = 4;

        /// <summary>How far, as a fraction of the body's height, a vertex may sit from the skin and still copy its weights directly.</summary>
        public float MaxDistance = 0.1f;

        /// <summary>A vertex facing away from the skin beneath it by more than this many degrees is weighted from its neighbours instead.</summary>
        public float MaxNormalAngle = 60f;

        /// <summary>Smoothing passes over the copied weights (Smooth mode only).</summary>
        public int SmoothIterations = 3;

        /// <summary>Hands finger and toe weights to the hand or foot, so props do not wobble with curling digits.</summary>
        public bool IgnoreDigitBones = true;

        /// <summary>
        /// A limb (arm, leg, neck...) that donates less than this share of the prop's weights only touches it by
        /// accident, like a hand resting against a skirt. Its weights are dropped and refilled from the
        /// neighbouring surface. 0 keeps every limb.
        /// </summary>
        public float MinLimbShare = 0.1f;

        /// <summary>
        /// Comma-separated bone names that must not move the prop, each with every bone below it. For a cape,
        /// "Elbow_L, Elbow_R, Head_M" stops the hands inside it and the turning head from dragging the cloth.
        /// Vertices that lose their weights this way are refilled from the cloth around them.
        /// </summary>
        public string IgnoredBones = string.Empty;

        /// <summary>
        /// Asset GUID of the rigged character the prop is skinned to. Empty = the prop library's default base
        /// character.
        /// </summary>
        public string BaseCharacterGuid = string.Empty;

        /// <summary>Where the prop sits relative to the base character's root. Identity = the prop was modelled in the character's own space.</summary>
        public Vector3 Position = Vector3.zero;
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Scale = Vector3.one;

        public Matrix4x4 Placement
        {
            get { return Matrix4x4.TRS(Position, Rotation, Scale); }
        }

        public void Sanitise()
        {
            MaxInfluences = Mathf.Clamp(MaxInfluences, 1, 4);
            MaxDistance = Mathf.Clamp(MaxDistance, 0.001f, 1f);
            MaxNormalAngle = Mathf.Clamp(MaxNormalAngle, 0f, 180f);
            SmoothIterations = Mathf.Clamp(SmoothIterations, 0, 50);
            MinLimbShare = Mathf.Clamp(MinLimbShare, 0f, 0.5f);

            // JsonUtility leaves a missing quaternion as (0,0,0,0), which is not a rotation.
            if (Rotation.x * Rotation.x + Rotation.y * Rotation.y + Rotation.z * Rotation.z + Rotation.w * Rotation.w < 1e-6f)
            {
                Rotation = Quaternion.identity;
            }
            else
            {
                Rotation = Quaternion.Normalize(Rotation);
            }

            if (Mathf.Approximately(Scale.x, 0f) || Mathf.Approximately(Scale.y, 0f) || Mathf.Approximately(Scale.z, 0f))
            {
                Scale = Vector3.one;
            }
        }

        public AutoSkinSettings Clone()
        {
            return (AutoSkinSettings)MemberwiseClone();
        }
    }

    /// <summary>
    /// Turns a static (unrigged) prop mesh into a skinned mesh bound to the base character's skeleton, by
    /// copying bone weights from the closest point on the base character's body. The result is saved as a
    /// skinned clothing entry in the prop library, so the existing swap pipeline puts it on any character.
    /// </summary>
    public static class CharacterCustomisationPotionRushAutoSkinner
    {
        /// <summary>FBX files dropped here are auto-skinned and added to the library on import.</summary>
        public const string DropFolderPath = "Assets/Art/Characters/AutoSkinProps";

        internal const string UserDataPrefix = "CharacterCustomisationPotionRush.AutoSkin:";

        /// <summary>
        /// How alike the skin normals where a limb touches the prop must be for the contact to count as
        /// one-sided (1 = all facing one way, 0 = all the way round). Above this, a minor limb is ignored.
        /// </summary>
        private const float OneSidedContact = 0.6f;

        private static readonly HashSet<string> SuppressedReimports = new HashSet<string>();

        public static bool IsInDropFolder(string assetPath)
        {
            return !string.IsNullOrEmpty(assetPath) &&
                   assetPath.Replace('\\', '/').StartsWith(DropFolderPath + "/", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsAutoSkinned(CharacterPropLibraryEntry entry)
        {
            return entry != null && entry.IsSkinnedMesh &&
                   entry.SourceModelName == CharacterCustomisationPotionRushPropExtractor.AutoSkinnedSource;
        }

        // ------------------------------------------------------------------------------------------------
        // Settings persistence
        // ------------------------------------------------------------------------------------------------

        public static AutoSkinSettings LoadSettings(GameObject prop)
        {
            var settings = new AutoSkinSettings();
            AssetImporter importer = prop != null ? AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(prop)) : null;
            if (importer != null && !string.IsNullOrEmpty(importer.userData) &&
                importer.userData.StartsWith(UserDataPrefix, StringComparison.Ordinal))
            {
                JsonUtility.FromJsonOverwrite(importer.userData.Substring(UserDataPrefix.Length), settings);
            }

            settings.Sanitise();
            return settings;
        }

        /// <summary>
        /// Writes the settings into the FBX's import settings. Returns false when the asset has no importer, or
        /// its user data already belongs to another tool and is left alone.
        /// </summary>
        public static bool SaveSettings(GameObject prop, AutoSkinSettings settings)
        {
            string path = prop != null ? AssetDatabase.GetAssetPath(prop) : null;
            AssetImporter importer = !string.IsNullOrEmpty(path) ? AssetImporter.GetAtPath(path) : null;
            if (importer == null)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(importer.userData) &&
                !importer.userData.StartsWith(UserDataPrefix, StringComparison.Ordinal))
            {
                Debug.LogWarning(string.Format(
                    "Auto-skin settings for '{0}' were not saved: its importer user data is used by something else.", path), prop);
                return false;
            }

            string json = UserDataPrefix + JsonUtility.ToJson(settings);
            if (importer.userData == json)
            {
                return true;
            }

            importer.userData = json;

            // The re-import this causes must not trigger a second, redundant bake from the drop folder.
            SuppressedReimports.Add(path);
            try
            {
                importer.SaveAndReimport();
            }
            finally
            {
                SuppressedReimports.Remove(path);
            }

            return true;
        }

        internal static bool IsReimportSuppressed(string assetPath)
        {
            return SuppressedReimports.Contains(assetPath);
        }

        // ------------------------------------------------------------------------------------------------
        // Bake
        // ------------------------------------------------------------------------------------------------

        /// <summary>
        /// Skins <paramref name="prop"/> to the base character's skeleton and adds or refreshes its library
        /// entry (the library is created if <paramref name="library"/> is null). Returns the entry, or null on
        /// failure; <paramref name="report"/> says what happened either way.
        /// </summary>
        public static CharacterPropLibraryEntry Bake(
            ref CharacterPropLibrary library, GameObject prop, AutoSkinSettings settings, out string report)
        {
            report = null;
            if (prop == null)
            {
                report = "Pick a static mesh to auto-skin.";
                return null;
            }

            settings = settings != null ? settings.Clone() : new AutoSkinSettings();
            settings.Sanitise();

            if (library == null)
            {
                library = AssetDatabase.LoadAssetAtPath<CharacterPropLibrary>(
                    CharacterCustomisationPotionRushPropExtractor.LibraryAssetPath);
            }

            GameObject baseCharacter = ResolveBaseCharacter(settings, library);
            if (baseCharacter == null)
            {
                report = string.Format(
                    "No character to skin '{0}' to. Pick a rigged character under 'Skin to character' in the Character Customisation tool.",
                    prop.name);
                return null;
            }

            var propNames = new HashSet<string>(
                library != null ? library.Props.Where(p => p != null && !string.IsNullOrEmpty(p.Name)).Select(p => p.Name) : Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            Body body = Body.Build(baseCharacter, settings.IgnoreDigitBones, propNames, out report);
            if (body == null)
            {
                return null;
            }

            List<Material> materials;
            Mesh mesh = CombineProp(prop, out materials, out report);
            if (mesh == null)
            {
                return null;
            }

            mesh.name = CharacterCustomisationPotionRushPropExtractor.MakeSafeFileName(prop.name) + "__autoskin";

            SkinResult skin = Skin(mesh, body, settings);
            ApplySkin(mesh, body, skin, settings.Placement);

            if (library == null)
            {
                library = CharacterCustomisationPotionRushPropExtractor.LoadOrCreateLibrary();
            }

            CharacterCustomisationPotionRushPropExtractor.EnsureFolder(CharacterCustomisationPotionRushPropExtractor.LibraryFolderPath);
            CharacterCustomisationPotionRushPropExtractor.EnsureFolder(CharacterCustomisationPotionRushPropExtractor.MeshFolderPath);

            string meshPath = string.Format("{0}/{1}.asset", CharacterCustomisationPotionRushPropExtractor.MeshFolderPath, mesh.name);
            Mesh meshAsset = CharacterCustomisationPotionRushPropExtractor.SaveMeshAsset(mesh, meshPath);
            UnityEngine.Object.DestroyImmediate(mesh);
            if (meshAsset == null)
            {
                report = string.Format("Could not save the skinned mesh to '{0}'.", meshPath);
                return null;
            }

            Transform[] usedBones = skin.UsedBones.Select(i => body.Bones[i]).ToArray();
            Matrix4x4 meshToRoot = body.Pose[body.RootBoneIndex].inverse * settings.Placement;

            var entry = new CharacterPropLibraryEntry
            {
                Name = prop.name,
                IsSkinnedMesh = true,
                SkinnedMesh = meshAsset,
                SourceAsset = EditorUtility.IsPersistent(prop) ? prop : null,
                BaseCharacter = baseCharacter,
                Materials = materials.ToArray(),
                BoneNames = usedBones.Select(bone => bone.name).ToArray(),
                BoneParentNames = usedBones.Select(CharacterCustomisationPotionRushPropExtractor.DescribeAncestors).ToArray(),
                RootBoneName = body.Bones[body.RootBoneIndex].name,
                AttachBoneName = body.Bones[body.RootBoneIndex].name,
                SourceModelName = CharacterCustomisationPotionRushPropExtractor.AutoSkinnedSource,
                LocalPosition = meshToRoot.GetColumn(3),
                LocalRotation = meshToRoot.rotation,
                LocalScale = meshToRoot.lossyScale,
                LocalBounds = PaddedBounds(TransformBounds(meshAsset.bounds, meshToRoot), 0.1f),
                Quality = settings.MaxInfluences == 1 ? SkinQuality.Bone1
                    : settings.MaxInfluences == 2 ? SkinQuality.Bone2
                    : SkinQuality.Auto,
                UpdateWhenOffscreen = false,
                SkinnedMotionVectors = true
            };

            Undo.RecordObject(library, "Auto-skin prop");
            if (library.BaseCharacter == null)
            {
                library.BaseCharacter = baseCharacter;
            }

            int existing = library.Props.FindIndex(p => p != null && p.Name == entry.Name);
            if (existing >= 0)
            {
                library.Props[existing] = entry;
            }
            else
            {
                library.Props.Add(entry);
            }

            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();

            report = string.Format(
                "'{0}' auto-skinned to '{7}' ({1}): {2} vertices on {3} bone(s) [{4}]. {5} vertices copied straight from the body, {6} filled in from their neighbours.",
                prop.name,
                ObjectNames.NicifyVariableName(settings.Mode.ToString()),
                meshAsset.vertexCount,
                usedBones.Length,
                string.Join(", ", entry.BoneNames.Take(6).ToArray()) + (usedBones.Length > 6 ? ", ..." : string.Empty),
                skin.ConfidentCount,
                skin.InpaintedCount,
                baseCharacter.name);
            if (skin.IgnoredLimbs.Length > 0)
            {
                report += string.Format(" Ignored limbs that only touch it from one side: {0}.", string.Join(", ", skin.IgnoredLimbs));
            }

            return entry;
        }

        /// <summary>
        /// The rigged character a prop is skinned to: the one its settings name, else the library's default.
        /// Null when neither is set or the asset is gone.
        /// </summary>
        public static GameObject ResolveBaseCharacter(AutoSkinSettings settings, CharacterPropLibrary library)
        {
            if (settings != null && !string.IsNullOrEmpty(settings.BaseCharacterGuid))
            {
                string path = AssetDatabase.GUIDToAssetPath(settings.BaseCharacterGuid);
                GameObject named = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (named != null)
                {
                    return named;
                }
            }

            return library != null && library.BaseCharacter != null ? library.BaseCharacter : null;
        }

        /// <summary>The asset GUID to store for a base character, or empty for one that is not an asset.</summary>
        public static string GuidOf(GameObject character)
        {
            string path = character != null && EditorUtility.IsPersistent(character) ? AssetDatabase.GetAssetPath(character) : null;
            return string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
        }

        /// <summary>
        /// The model or prefab asset a character in the scene was made from (the FBX of a character placed
        /// straight from it, even inside another prefab), or the character itself when it is already an asset.
        /// Null for a character that is not linked to any asset.
        /// </summary>
        public static GameObject ModelAssetOf(GameObject character)
        {
            if (character == null)
            {
                return null;
            }

            if (EditorUtility.IsPersistent(character))
            {
                return character.transform.root.gameObject;
            }

            GameObject source = PrefabUtility.GetCorrespondingObjectFromOriginalSource(character);
            return source != null && source.transform.parent == null ? source : null;
        }

        /// <summary>
        /// Whether <paramref name="character"/> can be auto-skinned to: it has skinned meshes with bones.
        /// </summary>
        public static bool IsRigged(GameObject character)
        {
            return character != null && character.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Any(r => r.sharedMesh != null && r.bones != null && r.bones.Length > 0);
        }

        /// <summary>Re-bakes every auto-skinned entry whose source FBX is still in the project.</summary>
        public static CharacterPropLibrary RebakeAll(CharacterPropLibrary library, out string report)
        {
            if (library == null)
            {
                library = CharacterCustomisationPotionRushPropExtractor.LoadOrCreateLibrary();
            }

            List<GameObject> sources = library.Props
                .Where(p => IsAutoSkinned(p) && p.SourceAsset != null)
                .Select(p => p.SourceAsset)
                .Distinct()
                .ToList();

            var failures = new List<string>();
            foreach (GameObject source in sources)
            {
                string single;
                if (Bake(ref library, source, LoadSettings(source), out single) == null)
                {
                    failures.Add(single);
                }
            }

            report = string.Format("Re-baked {0} auto-skinned prop(s).", sources.Count - failures.Count) +
                     (failures.Count > 0 ? "\n" + string.Join("\n", failures.ToArray()) : string.Empty);
            return library;
        }

        /// <summary>Drops auto-skinned entries whose source FBX has been deleted. Returns how many were removed.</summary>
        public static int PruneMissingSources(CharacterPropLibrary library)
        {
            if (library == null)
            {
                return 0;
            }

            Undo.RecordObject(library, "Remove auto-skinned props");
            int removed = library.Props.RemoveAll(p => IsAutoSkinned(p) && p.SourceAsset == null);
            if (removed > 0)
            {
                EditorUtility.SetDirty(library);
                AssetDatabase.SaveAssets();
            }

            return removed;
        }

        // ------------------------------------------------------------------------------------------------
        // Base character body: skin surface in the base character's imported pose, with its bone weights
        // ------------------------------------------------------------------------------------------------

        private sealed class Body
        {
            public readonly List<Transform> Bones = new List<Transform>();

            /// <summary>Bone-to-character-space matrices in the base character's imported pose.</summary>
            public readonly List<Matrix4x4> Pose = new List<Matrix4x4>();

            /// <summary>For each bone, the bone its weight is credited to (itself, or a hand/foot for digits).</summary>
            public int[] Effective;

            /// <summary>For each bone, the limb it belongs to: the bone chain below the nearest branching joint.</summary>
            public int[] Limb;
            public readonly List<string> LimbNames = new List<string>();

            public int RootBoneIndex;
            public Vector3[] Positions;
            public Vector3[] Normals;
            public int[] Triangles;

            // Per-vertex sparse weights: WeightStart[v] .. WeightStart[v] + WeightCount[v].
            public int[] WeightStart;
            public int[] WeightCount;
            public int[] WeightBone;
            public float[] WeightValue;

            public float Height;
            public TriangleGrid Grid;

            private readonly Dictionary<Transform, int> _index = new Dictionary<Transform, int>();

            /// <summary>
            /// The body is every skinned mesh of <paramref name="baseCharacter"/> except props it wears: meshes
            /// named after entries of the prop library (<paramref name="propNames"/>) or made by this tool. When
            /// the character is split into named body parts (arms, head, legs, torso, body), only those are used,
            /// so clothing modelled into the character does not count as skin.
            /// </summary>
            public static Body Build(GameObject baseCharacter, bool ignoreDigits, ICollection<string> propNames, out string report)
            {
                report = null;
                List<SkinnedMeshRenderer> rigged = baseCharacter
                    .GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => r.sharedMesh != null && r.bones != null && r.bones.Length > 0 &&
                                (propNames == null || !propNames.Contains(r.name)) &&
                                !r.sharedMesh.name.Contains("__autoskin") && !r.sharedMesh.name.Contains("__on_"))
                    .ToList();
                List<SkinnedMeshRenderer> bodyParts = rigged
                    .Where(r => !CharacterCustomisationPotionRushPropExtractor.IsOptionalSkinnedProp(r.name))
                    .ToList();
                List<SkinnedMeshRenderer> parts = bodyParts.Count > 0 ? bodyParts : rigged;
                if (parts.Count == 0)
                {
                    report = string.Format(
                        "'{0}' has no skinned body mesh to copy weights from. Pick a rigged character (a model or prefab with Skinned Mesh Renderers).",
                        baseCharacter.name);
                    return null;
                }

                var body = new Body();
                Matrix4x4 toCharacter = baseCharacter.transform.worldToLocalMatrix;

                var positions = new List<Vector3>();
                var normals = new List<Vector3>();
                var triangles = new List<int>();
                var starts = new List<int>();
                var counts = new List<int>();
                var weightBones = new List<int>();
                var weightValues = new List<float>();

                foreach (SkinnedMeshRenderer part in parts)
                {
                    Mesh mesh = part.sharedMesh;
                    Transform[] bones = part.bones;
                    Matrix4x4[] bindposes = mesh.bindposes;
                    int[] local = bones.Select(bone => bone != null ? body.IndexOf(bone, toCharacter) : -1).ToArray();

                    // Skinning matrix per bone: mesh space -> character space, in the imported pose.
                    var skinning = new Matrix4x4[bones.Length];
                    for (int b = 0; b < bones.Length; b++)
                    {
                        skinning[b] = local[b] >= 0 && b < bindposes.Length
                            ? body.Pose[local[b]] * bindposes[b]
                            : toCharacter * part.transform.localToWorldMatrix;
                    }

                    Vector3[] vertices = mesh.vertices;
                    Vector3[] vertexNormals = mesh.normals;
                    byte[] perVertex = mesh.GetBonesPerVertex().ToArray();
                    BoneWeight1[] weights = mesh.GetAllBoneWeights().ToArray();

                    int vertexOffset = positions.Count;
                    int cursor = 0;
                    for (int v = 0; v < vertices.Length; v++)
                    {
                        int n = v < perVertex.Length ? perVertex[v] : 0;
                        Vector3 position = Vector3.zero;
                        Vector3 normal = Vector3.zero;
                        float total = 0f;

                        starts.Add(weightBones.Count);
                        for (int k = 0; k < n; k++)
                        {
                            BoneWeight1 w = weights[cursor + k];
                            if (w.boneIndex < 0 || w.boneIndex >= bones.Length || w.weight <= 0f)
                            {
                                continue;
                            }

                            position += w.weight * skinning[w.boneIndex].MultiplyPoint3x4(vertices[v]);
                            if (vertexNormals.Length > v)
                            {
                                normal += w.weight * skinning[w.boneIndex].MultiplyVector(vertexNormals[v]);
                            }

                            total += w.weight;
                            if (local[w.boneIndex] >= 0)
                            {
                                weightBones.Add(local[w.boneIndex]);
                                weightValues.Add(w.weight);
                            }
                        }

                        cursor += n;
                        counts.Add(weightBones.Count - starts[starts.Count - 1]);

                        if (total <= 0f)
                        {
                            Matrix4x4 rigid = toCharacter * part.transform.localToWorldMatrix;
                            position = rigid.MultiplyPoint3x4(vertices[v]);
                            normal = vertexNormals.Length > v ? rigid.MultiplyVector(vertexNormals[v]) : Vector3.up;
                        }
                        else
                        {
                            position /= total;
                        }

                        positions.Add(position);
                        normals.Add(normal.sqrMagnitude > 0f ? normal.normalized : Vector3.up);
                    }

                    foreach (int index in mesh.triangles)
                    {
                        triangles.Add(vertexOffset + index);
                    }
                }

                body.Positions = positions.ToArray();
                body.Normals = normals.ToArray();
                body.Triangles = triangles.ToArray();
                body.WeightStart = starts.ToArray();
                body.WeightCount = counts.ToArray();
                body.WeightBone = weightBones.ToArray();
                body.WeightValue = weightValues.ToArray();

                Bounds bounds = new Bounds(body.Positions[0], Vector3.zero);
                foreach (Vector3 p in body.Positions)
                {
                    bounds.Encapsulate(p);
                }

                body.Height = Mathf.Max(bounds.size.y, 0.01f);
                body.Grid = new TriangleGrid(body.Positions, body.Triangles);

                // Root: the shallowest bone a body part uses as its root.
                Transform root = parts
                    .Select(r => r.rootBone)
                    .Where(t => t != null)
                    .OrderBy(Depth)
                    .FirstOrDefault() ?? body.Bones.OrderBy(Depth).First();
                body.RootBoneIndex = body.IndexOf(root, toCharacter);

                body.Effective = new int[body.Bones.Count];
                for (int i = 0; i < body.Bones.Count; i++)
                {
                    body.Effective[i] = i;
                    if (!ignoreDigits || !IsDigitBone(body.Bones[i].name))
                    {
                        continue;
                    }

                    for (Transform parent = body.Bones[i].parent; parent != null; parent = parent.parent)
                    {
                        int parentIndex;
                        if (body._index.TryGetValue(parent, out parentIndex) && !IsDigitBone(parent.name))
                        {
                            body.Effective[i] = parentIndex;
                            break;
                        }
                    }
                }

                body.BuildLimbs();
                return body;
            }

            /// <summary>
            /// Splits the skeleton into limbs at its branching joints: Chest_M splits into the two arms and the
            /// neck, Root_M into the two legs and the spine. A limb is named after its first bone.
            /// </summary>
            private void BuildLimbs()
            {
                var skeleton = new HashSet<Transform>();
                foreach (Transform bone in Bones)
                {
                    for (Transform t = bone; t != null && skeleton.Add(t); t = t.parent)
                    {
                    }
                }

                Func<Transform, bool> branches = joint =>
                {
                    int children = 0;
                    for (int c = 0; c < joint.childCount; c++)
                    {
                        if (skeleton.Contains(joint.GetChild(c)) && ++children > 1)
                        {
                            return true;
                        }
                    }

                    return false;
                };

                var limbOf = new Dictionary<Transform, int>();
                Limb = new int[Bones.Count];
                for (int i = 0; i < Bones.Count; i++)
                {
                    Transform start = Bones[i];
                    while (start.parent != null && !branches(start.parent))
                    {
                        start = start.parent;
                    }

                    int limb;
                    if (!limbOf.TryGetValue(start, out limb))
                    {
                        limb = LimbNames.Count;
                        limbOf.Add(start, limb);
                        LimbNames.Add(start.name);
                    }

                    Limb[i] = limb;
                }
            }

            private int IndexOf(Transform bone, Matrix4x4 toCharacter)
            {
                int index;
                if (_index.TryGetValue(bone, out index))
                {
                    return index;
                }

                index = Bones.Count;
                Bones.Add(bone);
                Pose.Add(toCharacter * bone.localToWorldMatrix);
                _index.Add(bone, index);
                return index;
            }

            /// <summary>The nearest bone above <paramref name="bone"/> that the body uses, or -1.</summary>
            public int ParentBone(int bone)
            {
                for (Transform t = Bones[bone].parent; t != null; t = t.parent)
                {
                    int index;
                    if (_index.TryGetValue(t, out index))
                    {
                        return index;
                    }
                }

                return -1;
            }

            public int BoneDepth(int bone)
            {
                return Depth(Bones[bone]);
            }

            private static int Depth(Transform t)
            {
                int depth = 0;
                for (; t != null; t = t.parent)
                {
                    depth++;
                }

                return depth;
            }
        }

        private static bool IsDigitBone(string boneName)
        {
            string name = boneName.ToLowerInvariant();
            return new[] { "finger", "thumb", "index", "middle", "ring", "pinky", "toe", "end" }
                .Any(token => name.Contains(token));
        }

        // ------------------------------------------------------------------------------------------------
        // Prop mesh
        // ------------------------------------------------------------------------------------------------

        /// <summary>
        /// Merges every Mesh Renderer of the prop into one mesh in the prop root's space, one submesh per
        /// material slot.
        /// </summary>
        private static Mesh CombineProp(GameObject prop, out List<Material> materials, out string report)
        {
            report = null;
            materials = new List<Material>();

            if (prop.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.sharedMesh != null && r.bones != null && r.bones.Length > 0))
            {
                Debug.LogWarning(string.Format(
                    "'{0}' already has a skinned mesh. Its own rig is ignored and it is skinned to the base character.", prop.name), prop);
            }

            var instances = new List<CombineInstance>();
            Matrix4x4 toProp = prop.transform.worldToLocalMatrix;
            int vertexTotal = 0;

            foreach (Renderer renderer in prop.GetComponentsInChildren<Renderer>(true))
            {
                Mesh source = null;
                var filter = renderer.GetComponent<MeshFilter>();
                if (renderer is MeshRenderer && filter != null)
                {
                    source = filter.sharedMesh;
                }
                else if (renderer is SkinnedMeshRenderer)
                {
                    source = ((SkinnedMeshRenderer)renderer).sharedMesh;
                }

                if (source == null)
                {
                    continue;
                }

                Material[] shared = renderer.sharedMaterials;
                for (int sub = 0; sub < source.subMeshCount; sub++)
                {
                    instances.Add(new CombineInstance
                    {
                        mesh = source,
                        subMeshIndex = sub,
                        transform = toProp * renderer.transform.localToWorldMatrix
                    });
                    materials.Add(shared.Length == 0 ? null : shared[Mathf.Min(sub, shared.Length - 1)]);

                    // CombineMeshes copies every vertex of the source once per submesh it takes.
                    vertexTotal += source.vertexCount;
                }
            }

            if (instances.Count == 0)
            {
                report = string.Format("'{0}' has no meshes to auto-skin.", prop.name);
                return null;
            }

            var mesh = new Mesh
            {
                indexFormat = vertexTotal > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.CombineMeshes(instances.ToArray(), false, true, false);
            RemoveUnusedVertices(mesh);

            if (mesh.normals == null || mesh.normals.Length != mesh.vertexCount)
            {
                mesh.RecalculateNormals();
            }

            return mesh;
        }

        /// <summary>
        /// Drops the vertices no triangle uses. Combining a mesh one submesh at a time copies all of its vertices
        /// for each submesh, so a three-material prop would otherwise carry each vertex three times.
        /// </summary>
        private static void RemoveUnusedVertices(Mesh mesh)
        {
            int count = mesh.vertexCount;
            var triangles = new int[mesh.subMeshCount][];
            var remap = new int[count];
            for (int i = 0; i < count; i++)
            {
                remap[i] = -1;
            }

            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                triangles[s] = mesh.GetTriangles(s);
                foreach (int index in triangles[s])
                {
                    remap[index] = 0;
                }
            }

            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                if (remap[i] == 0)
                {
                    remap[i] = kept++;
                }
            }

            if (kept == count)
            {
                return;
            }

            Vector3[] vertices = Kept(mesh.vertices, remap).ToArray();
            Vector3[] normals = mesh.normals.Length == count ? Kept(mesh.normals, remap).ToArray() : null;
            Vector4[] tangents = mesh.tangents.Length == count ? Kept(mesh.tangents, remap).ToArray() : null;
            Color[] colors = mesh.colors.Length == count ? Kept(mesh.colors, remap).ToArray() : null;
            var uvs = new List<Vector4>[8];
            var uvDimensions = new int[8];
            for (int channel = 0; channel < 8; channel++)
            {
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
                if (!mesh.HasVertexAttribute(attribute))
                {
                    continue;
                }

                var values = new List<Vector4>();
                mesh.GetUVs(channel, values);
                uvs[channel] = Kept(values, remap).ToList();
                uvDimensions[channel] = mesh.GetVertexAttributeDimension(attribute);
            }

            mesh.Clear();
            mesh.indexFormat = kept > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.vertices = vertices;
            if (normals != null) mesh.normals = normals;
            if (tangents != null) mesh.tangents = tangents;
            if (colors != null) mesh.colors = colors;
            for (int channel = 0; channel < 8; channel++)
            {
                if (uvs[channel] == null)
                {
                    continue;
                }

                switch (uvDimensions[channel])
                {
                    case 2: mesh.SetUVs(channel, uvs[channel].Select(v => (Vector2)v).ToList()); break;
                    case 3: mesh.SetUVs(channel, uvs[channel].Select(v => (Vector3)v).ToList()); break;
                    default: mesh.SetUVs(channel, uvs[channel]); break;
                }
            }

            mesh.subMeshCount = triangles.Length;
            for (int s = 0; s < triangles.Length; s++)
            {
                mesh.SetTriangles(triangles[s].Select(index => remap[index]).ToArray(), s, false);
            }

            mesh.RecalculateBounds();
        }

        /// <summary>The values whose vertex survives <paramref name="remap"/> (index >= 0), in order.</summary>
        private static IEnumerable<T> Kept<T>(IEnumerable<T> values, int[] remap)
        {
            return values.Where((value, index) => remap[index] >= 0);
        }

        // ------------------------------------------------------------------------------------------------
        // Weight transfer
        // ------------------------------------------------------------------------------------------------

        private sealed class SkinResult
        {
            /// <summary>Per welded vertex: dense weights over the body's bones.</summary>
            public float[][] Weights;

            /// <summary>Mesh vertex -> welded vertex.</summary>
            public int[] Weld;

            public int[] UsedBones;
            public int ConfidentCount;
            public int InpaintedCount;
            public string[] IgnoredLimbs = Array.Empty<string>();
        }

        private static SkinResult Skin(Mesh mesh, Body body, AutoSkinSettings settings)
        {
            Matrix4x4 placement = settings.Placement;
            Matrix4x4 normalMatrix = placement.inverse.transpose;
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            int boneCount = body.Bones.Count;

            // 1. Weld: UV and normal seams split vertices that share a position. They must share weights,
            // or the seam tears open as soon as the prop bends.
            int[] weld = new int[vertices.Length];
            var weldIndex = new Dictionary<Vector3Int, int>();
            var weldPositions = new List<Vector3>();
            var weldNormals = new List<Vector3>();
            for (int v = 0; v < vertices.Length; v++)
            {
                var key = new Vector3Int(
                    Mathf.RoundToInt(vertices[v].x * 10000f),
                    Mathf.RoundToInt(vertices[v].y * 10000f),
                    Mathf.RoundToInt(vertices[v].z * 10000f));
                int group;
                if (!weldIndex.TryGetValue(key, out group))
                {
                    group = weldPositions.Count;
                    weldIndex.Add(key, group);
                    weldPositions.Add(placement.MultiplyPoint3x4(vertices[v]));
                    weldNormals.Add(Vector3.zero);
                }

                weld[v] = group;
                weldNormals[group] += normalMatrix.MultiplyVector(normals[v]).normalized;
            }

            int count = weldPositions.Count;

            // 2. Neighbours over the welded surface.
            var neighbours = new HashSet<int>[count];
            for (int i = 0; i < count; i++)
            {
                neighbours[i] = new HashSet<int>();
            }

            int[] triangles = mesh.triangles;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = weld[triangles[t]], b = weld[triangles[t + 1]], c = weld[triangles[t + 2]];
                Link(neighbours, a, b);
                Link(neighbours, b, c);
                Link(neighbours, c, a);
            }

            int[][] adjacency = neighbours.Select(n => n.ToArray()).ToArray();

            // 3. Copy weights from the closest point on the body.
            float maxDistance = settings.MaxDistance * body.Height;
            float closeEnough = maxDistance * 0.25f;
            float minDot = Mathf.Cos(settings.MaxNormalAngle * Mathf.Deg2Rad);

            var weights = new float[count][];
            var known = new bool[count];
            var distance = new float[count];
            var raw = new float[count][];
            var skinNormals = new Vector3[count];
            int confident = 0;

            for (int g = 0; g < count; g++)
            {
                Vector3 bary;
                float d;
                int triangle = body.Grid.Closest(weldPositions[g], out bary, out d);
                distance[g] = d;
                raw[g] = new float[boneCount];

                if (triangle < 0)
                {
                    continue;
                }

                int i0 = body.Triangles[triangle * 3];
                int i1 = body.Triangles[triangle * 3 + 1];
                int i2 = body.Triangles[triangle * 3 + 2];
                AddWeights(body, i0, bary.x, raw[g]);
                AddWeights(body, i1, bary.y, raw[g]);
                AddWeights(body, i2, bary.z, raw[g]);

                Vector3 skinNormal = (body.Normals[i0] * bary.x + body.Normals[i1] * bary.y + body.Normals[i2] * bary.z).normalized;
                skinNormals[g] = skinNormal;
                Vector3 propNormal = weldNormals[g].normalized;
                bool facesSkin = propNormal.sqrMagnitude < 0.5f || Vector3.Dot(propNormal, skinNormal) >= minDot;

                if (d <= closeEnough || (d <= maxDistance && facesSkin))
                {
                    weights[g] = (float[])raw[g].Clone();
                    known[g] = true;
                    confident++;
                }
            }

            // 3b. Limbs that only brush against the prop (a hand hanging beside a skirt) would tear a patch out
            // of it whenever they move. Their weights are dropped; vertices that relied on them are refilled.
            // A limb is only dropped when it is minor AND touches the prop from one side. A limb the prop goes
            // around (a leg inside a robe, an arm inside a sleeve) is worn, however small its share: around it,
            // the skin normals at the matched points face every way and average out, while beside it they agree.
            var ignoredLimbs = new List<string>();
            if (settings.MinLimbShare > 0f && confident > 0)
            {
                var share = new float[body.LimbNames.Count];
                var normalSum = new Vector3[body.LimbNames.Count];
                float total = 0f;
                for (int g = 0; g < count; g++)
                {
                    if (!known[g])
                    {
                        continue;
                    }

                    for (int b = 0; b < boneCount; b++)
                    {
                        int limb = body.Limb[body.Effective[b]];
                        share[limb] += weights[g][b];
                        normalSum[limb] += weights[g][b] * skinNormals[g];
                        total += weights[g][b];
                    }
                }

                int rootLimb = body.Limb[body.RootBoneIndex];
                int largest = Array.IndexOf(share, share.Max());
                var dropped = new bool[share.Length];
                for (int l = 0; l < share.Length; l++)
                {
                    float oneSided = share[l] > 0f ? (normalSum[l] / share[l]).magnitude : 1f;
                    dropped[l] = share[l] > 0f && share[l] < settings.MinLimbShare * total && oneSided > OneSidedContact &&
                                 l != rootLimb && l != largest;
                    if (dropped[l])
                    {
                        ignoredLimbs.Add(body.LimbNames[l]);
                    }
                }

                if (ignoredLimbs.Count > 0)
                {
                    for (int g = 0; g < count; g++)
                    {
                        float before = 0f, after = 0f;
                        for (int b = 0; b < boneCount; b++)
                        {
                            before += raw[g][b];
                            if (dropped[body.Limb[body.Effective[b]]])
                            {
                                raw[g][b] = 0f;
                                if (weights[g] != null)
                                {
                                    weights[g][b] = 0f;
                                }
                            }

                            after += raw[g][b];
                        }

                        if (known[g] && after < 0.5f * before)
                        {
                            known[g] = false;
                            weights[g] = null;
                            confident--;
                        }
                    }
                }
            }

            // 3c. Bones the settings rule out (and everything below them) give the prop nothing. Vertices that
            // relied on them are refilled from the cloth around them, not handed to the parent bone, so a hand
            // inside a cape does not become a shoulder swinging the whole hem.
            bool[] excluded = ExcludedBones(body, settings.IgnoredBones);
            if (excluded.Any(e => e))
            {
                for (int g = 0; g < count; g++)
                {
                    float before = 0f, after = 0f;
                    for (int b = 0; b < boneCount; b++)
                    {
                        before += raw[g][b];
                        if (excluded[b])
                        {
                            raw[g][b] = 0f;
                            if (weights[g] != null)
                            {
                                weights[g][b] = 0f;
                            }
                        }

                        after += raw[g][b];
                    }

                    if (known[g] && after < 0.5f * before)
                    {
                        known[g] = false;
                        weights[g] = null;
                        confident--;
                    }
                }
            }

            // 4. Pieces of the mesh (connected islands).
            int[] island = Islands(count, adjacency);
            int islandCount = island.Length == 0 ? 0 : island.Max() + 1;

            // 5. Fill in the rest from the confident vertices around them. A piece with no confident vertex at
            // all (a sword held away from the body) takes the weights of its point nearest the body.
            var islandHasKnown = new bool[islandCount];
            var islandNearest = Enumerable.Repeat(-1, islandCount).ToArray();
            for (int g = 0; g < count; g++)
            {
                islandHasKnown[island[g]] |= known[g];
                int nearest = islandNearest[island[g]];
                if (nearest < 0 || distance[g] < distance[nearest])
                {
                    islandNearest[island[g]] = g;
                }
            }

            int inpainted = 0;
            for (int g = 0; g < count; g++)
            {
                if (!known[g] && !islandHasKnown[island[g]])
                {
                    weights[g] = (float[])raw[islandNearest[island[g]]].Clone();
                    inpainted++;
                }
            }

            inpainted += Inpaint(weights, known, adjacency, island, islandHasKnown, boneCount);

            // 5b. A piece sewn onto another piece (an embroidered leaf, a badge, a button) sits too far from the
            // body to copy weights, so step 5 gave it the bone nearest the body and it would slide over the
            // cloth beneath it. When it is closer to another piece than to the body, it follows that piece.
            AttachSewnOnPieces(weldPositions, weights, distance, island, islandHasKnown, maxDistance);

            // 6. Shape the weights for the chosen mode.
            switch (settings.Mode)
            {
                case AutoSkinMode.Smooth:
                    Smooth(weights, adjacency, settings.SmoothIterations);
                    KeepLimbsOffTheBody(weights, weldPositions, body, LimbJointFade * body.Height);

                    // Smoothing blends each sewn-on piece into one average of the cloth beneath it, so where the
                    // cloth's weights change quickly (a hem driven by the feet) the piece slides over the cloth and
                    // sinks into it. Attaching again copies the cloth's final weights point by point.
                    AttachSewnOnPieces(weldPositions, weights, distance, island, islandHasKnown, maxDistance);
                    break;
                case AutoSkinMode.Rigid:
                    MakeRigid(weights, Enumerable.Repeat(0, count).ToArray(), 1, body);
                    break;
                case AutoSkinMode.RigidPerPiece:
                    MakeRigid(weights, island, islandCount, body);
                    break;
            }

            // 6b. Both faces of a thin double-sided piece (a cape and its lining, a hat brim's top and underside)
            // must move as one. The inner face looks away from the skin, so it was filled in from its neighbours
            // rather than copied, and ends up weighted differently from the face just outside it; in a strong
            // pose the two then cross and the inner face shows through as a tear. It takes the outer face's weights.
            ShareShellWeights(weldPositions, weldNormals, skinNormals, weights, ShellThickness * body.Height);

            // 7. Credit digits to their hand or foot, keep the strongest few influences, normalise.
            var used = new HashSet<int>();
            for (int g = 0; g < count; g++)
            {
                weights[g] = Finalise(weights[g], body, settings.MaxInfluences);
                for (int b = 0; b < boneCount; b++)
                {
                    if (weights[g][b] > 0f)
                    {
                        used.Add(b);
                    }
                }
            }

            return new SkinResult
            {
                Weights = weights,
                Weld = weld,
                UsedBones = used.OrderBy(b => b).ToArray(),
                ConfidentCount = confident,
                InpaintedCount = inpainted,
                IgnoredLimbs = ignoredLimbs.ToArray()
            };
        }

        /// <summary>
        /// The thickest a double-sided piece can be and still have its two faces treated as one shell, as a
        /// fraction of the body's height (about 2 cm on the base character).
        /// </summary>
        private const float ShellThickness = 0.015f;

        /// <summary>
        /// How far onto the body side of a limb's joint the limb's hold on the cloth fades out, as a fraction of
        /// the body's height (about 5 cm on the base character).
        /// </summary>
        private const float LimbJointFade = 0.04f;

        /// <summary>
        /// Cloth on the body side of a limb's joint follows the bone above that joint instead of the limb. Heavy
        /// smoothing spreads an upper arm's weight up over the shoulder to the collar, so the collar beside the
        /// neck tilted with every arm swing and opened up to show the inside of the cloth. Each limb bone keeps
        /// its full weight past the plane through its joint (square to the bone), and hands it to its parent
        /// over <paramref name="fade"/> on the near side. Deepest bones go first, so weight an elbow gives up
        /// can be passed on again by the shoulder. Bones of the root's own limb are left alone.
        /// </summary>
        private static void KeepLimbsOffTheBody(float[][] weights, List<Vector3> positions, Body body, float fade)
        {
            int boneCount = body.Bones.Count;
            int rootLimb = body.Limb[body.RootBoneIndex];
            var parent = new int[boneCount];
            for (int b = 0; b < boneCount; b++)
            {
                parent[b] = body.ParentBone(b);
            }

            var joint = new Vector3[boneCount];
            var axis = new Vector3[boneCount];
            var bones = new List<int>();
            for (int b = 0; b < boneCount; b++)
            {
                if (parent[b] < 0 || body.Effective[b] != b || body.Limb[b] == rootLimb)
                {
                    continue;
                }

                int bone = b;
                int[] children = Enumerable.Range(0, boneCount)
                    .Where(c => parent[c] == bone && body.Effective[c] == c && body.Limb[c] == body.Limb[bone])
                    .ToArray();
                if (children.Length != 1)
                {
                    continue;
                }

                joint[b] = body.Pose[b].MultiplyPoint3x4(Vector3.zero);
                Vector3 along = body.Pose[children[0]].MultiplyPoint3x4(Vector3.zero) - joint[b];
                if (along.sqrMagnitude < 1e-8f)
                {
                    continue;
                }

                axis[b] = along.normalized;
                bones.Add(b);
            }

            bones.Sort((a, b) => body.BoneDepth(b).CompareTo(body.BoneDepth(a)));
            for (int v = 0; v < weights.Length; v++)
            {
                foreach (int b in bones)
                {
                    float w = weights[v][b];
                    if (w <= 0f)
                    {
                        continue;
                    }

                    float side = Vector3.Dot(positions[v] - joint[b], axis[b]);
                    if (side >= 0f)
                    {
                        continue;
                    }

                    float moved = w * (1f - Mathf.SmoothStep(0f, 1f, 1f + side / fade));
                    weights[v][b] -= moved;
                    weights[v][parent[b]] += moved;
                }
            }
        }

        /// <summary>
        /// Gives every vertex on the inner face of a thin shell (its normal looks away from the skin it sits on)
        /// the weights of the nearest outer-face vertex facing the other way, within <paramref name="thickness"/>.
        /// Single-sided props have no such pairs and are left alone. Returns how many vertices were matched.
        /// </summary>
        private static int ShareShellWeights(List<Vector3> positions, List<Vector3> normals, Vector3[] skinNormals,
            float[][] weights, float thickness)
        {
            int count = positions.Count;
            var unit = new Vector3[count];
            for (int g = 0; g < count; g++)
            {
                unit[g] = normals[g].sqrMagnitude > 1e-12f ? normals[g].normalized : Vector3.zero;
            }

            Func<Vector3, Vector3Int> cellOf = p => new Vector3Int(
                Mathf.FloorToInt(p.x / thickness), Mathf.FloorToInt(p.y / thickness), Mathf.FloorToInt(p.z / thickness));

            // Outer-face vertices, bucketed by position.
            var grid = new Dictionary<Vector3Int, List<int>>();
            for (int g = 0; g < count; g++)
            {
                if (unit[g] == Vector3.zero || Vector3.Dot(unit[g], skinNormals[g]) <= 0f)
                {
                    continue;
                }

                List<int> bucket;
                Vector3Int cell = cellOf(positions[g]);
                if (!grid.TryGetValue(cell, out bucket))
                {
                    grid[cell] = bucket = new List<int>();
                }

                bucket.Add(g);
            }

            // Copy from the outer faces into a new array first, so no vertex copies an already copied one.
            var source = new int[count];
            int matched = 0;
            for (int g = 0; g < count; g++)
            {
                source[g] = -1;
                if (unit[g] == Vector3.zero || Vector3.Dot(unit[g], skinNormals[g]) >= 0f)
                {
                    continue;
                }

                Vector3Int cell = cellOf(positions[g]);
                float best = thickness * thickness;
                for (int x = -1; x <= 1; x++)
                {
                    for (int y = -1; y <= 1; y++)
                    {
                        for (int z = -1; z <= 1; z++)
                        {
                            List<int> bucket;
                            if (!grid.TryGetValue(cell + new Vector3Int(x, y, z), out bucket))
                            {
                                continue;
                            }

                            foreach (int h in bucket)
                            {
                                float d = (positions[h] - positions[g]).sqrMagnitude;
                                if (d < best && Vector3.Dot(unit[h], unit[g]) < -0.5f)
                                {
                                    best = d;
                                    source[g] = h;
                                }
                            }
                        }
                    }
                }
            }

            for (int g = 0; g < count; g++)
            {
                if (source[g] >= 0)
                {
                    weights[g] = (float[])weights[source[g]].Clone();
                    matched++;
                }
            }

            return matched;
        }

        /// <summary>
        /// Per body bone: true when it, or a bone above it, is named in <paramref name="ignoredBones"/>. Names
        /// are matched the way props are bound to a skeleton, so "Head_M" also finds a Mixamo "mixamorig:Head".
        /// </summary>
        private static bool[] ExcludedBones(Body body, string ignoredBones)
        {
            var result = new bool[body.Bones.Count];
            if (string.IsNullOrEmpty(ignoredBones))
            {
                return result;
            }

            var skeleton = new BoneMap(null, true);
            foreach (Transform bone in body.Bones)
            {
                for (Transform t = bone; t != null; t = t.parent)
                {
                    skeleton.Add(t);
                }
            }

            var ignored = new HashSet<Transform>(
                ignoredBones.Split(',')
                    .Select(n => n.Trim())
                    .Where(n => n.Length > 0)
                    .Select(skeleton.Find)
                    .Where(t => t != null));

            for (int b = 0; b < body.Bones.Count; b++)
            {
                for (Transform t = body.Bones[b]; t != null; t = t.parent)
                {
                    if (ignored.Contains(t))
                    {
                        result[b] = true;
                        break;
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Every vertex of a piece with no confident weights takes the weights of the closest vertex on a piece
        /// that has them, provided the piece is within <paramref name="maxGap"/> of that other piece and nearer to
        /// it than to the body. Pieces held away from everything (a sword in the hand) are left as they were.
        /// </summary>
        private static void AttachSewnOnPieces(
            List<Vector3> positions, float[][] weights, float[] bodyDistance, int[] island, bool[] islandHasKnown, float maxGap)
        {
            var anchored = new List<int>();
            var floating = new List<int>();
            for (int g = 0; g < positions.Count; g++)
            {
                (islandHasKnown[island[g]] ? anchored : floating).Add(g);
            }

            if (anchored.Count == 0 || floating.Count == 0)
            {
                return;
            }

            var nearest = new Dictionary<int, int>(floating.Count);
            var pieceGap = new Dictionary<int, float>();
            var pieceBody = new Dictionary<int, float>();
            foreach (int g in floating)
            {
                Vector3 p = positions[g];
                int best = -1;
                float bestSqr = float.MaxValue;
                foreach (int a in anchored)
                {
                    float sqr = (positions[a] - p).sqrMagnitude;
                    if (sqr < bestSqr)
                    {
                        bestSqr = sqr;
                        best = a;
                    }
                }

                nearest[g] = best;
                int piece = island[g];
                float gap = Mathf.Sqrt(bestSqr);
                float gapSoFar, bodySoFar;
                pieceGap[piece] = pieceGap.TryGetValue(piece, out gapSoFar) ? Mathf.Min(gapSoFar, gap) : gap;
                pieceBody[piece] = pieceBody.TryGetValue(piece, out bodySoFar) ? Mathf.Min(bodySoFar, bodyDistance[g]) : bodyDistance[g];
            }

            // A piece whose only nearby skin belongs to ignored bones (a hood rolled round the neck when the head
            // is ignored) has nothing on the body to follow, and would otherwise fall back to the root bone and
            // part from the cloth it sits on as soon as the chest moves. It follows that cloth even when it is
            // also touching the body.
            var pieceHasWeights = new HashSet<int>();
            foreach (int g in floating)
            {
                if (weights[g] != null && weights[g].Sum() > 1e-4f)
                {
                    pieceHasWeights.Add(island[g]);
                }
            }

            foreach (int g in floating)
            {
                int piece = island[g];
                if (pieceGap[piece] <= maxGap && (pieceGap[piece] < pieceBody[piece] || !pieceHasWeights.Contains(piece)))
                {
                    weights[g] = (float[])weights[nearest[g]].Clone();
                }
            }
        }

        private static void Link(HashSet<int>[] neighbours, int a, int b)
        {
            if (a == b)
            {
                return;
            }

            neighbours[a].Add(b);
            neighbours[b].Add(a);
        }

        private static void AddWeights(Body body, int vertex, float factor, float[] into)
        {
            if (factor <= 0f)
            {
                return;
            }

            int start = body.WeightStart[vertex];
            int end = start + body.WeightCount[vertex];
            for (int k = start; k < end; k++)
            {
                into[body.WeightBone[k]] += factor * body.WeightValue[k];
            }
        }

        private static int[] Islands(int count, int[][] adjacency)
        {
            var island = Enumerable.Repeat(-1, count).ToArray();
            int next = 0;
            var stack = new Stack<int>();
            for (int start = 0; start < count; start++)
            {
                if (island[start] >= 0)
                {
                    continue;
                }

                island[start] = next;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int v = stack.Pop();
                    foreach (int n in adjacency[v])
                    {
                        if (island[n] < 0)
                        {
                            island[n] = next;
                            stack.Push(n);
                        }
                    }
                }

                next++;
            }

            return island;
        }

        /// <summary>
        /// Gives every vertex without trustworthy weights the weights of the confident surface around it:
        /// first spreading outwards ring by ring, then relaxing so the filled area blends smoothly into its
        /// border. Returns how many vertices were filled.
        /// </summary>
        private static int Inpaint(float[][] weights, bool[] known, int[][] adjacency, int[] island, bool[] islandHasKnown, int boneCount)
        {
            int count = weights.Length;
            var filled = new bool[count];
            var frontier = new List<int>();
            var unknown = new List<int>();

            for (int g = 0; g < count; g++)
            {
                if (known[g])
                {
                    filled[g] = true;
                    frontier.Add(g);
                }
                else if (islandHasKnown[island[g]])
                {
                    unknown.Add(g);
                }
            }

            // Ring by ring outwards from the confident vertices.
            while (frontier.Count > 0)
            {
                var nextRing = new List<int>();
                var ring = new HashSet<int>();
                foreach (int v in frontier)
                {
                    foreach (int n in adjacency[v])
                    {
                        if (!filled[n] && ring.Add(n))
                        {
                            nextRing.Add(n);
                        }
                    }
                }

                foreach (int v in nextRing)
                {
                    var sum = new float[boneCount];
                    int contributors = 0;
                    foreach (int n in adjacency[v])
                    {
                        if (filled[n] && weights[n] != null)
                        {
                            Accumulate(sum, weights[n], 1f);
                            contributors++;
                        }
                    }

                    weights[v] = contributors > 0 ? Scale(sum, 1f / contributors) : new float[boneCount];
                }

                foreach (int v in nextRing)
                {
                    filled[v] = true;
                }

                frontier = nextRing;
            }

            // Relax the filled region with the confident vertices held fixed.
            for (int iteration = 0; iteration < 30 && unknown.Count > 0; iteration++)
            {
                foreach (int v in unknown)
                {
                    if (adjacency[v].Length == 0)
                    {
                        continue;
                    }

                    var sum = new float[boneCount];
                    foreach (int n in adjacency[v])
                    {
                        if (weights[n] != null)
                        {
                            Accumulate(sum, weights[n], 1f);
                        }
                    }

                    weights[v] = Scale(sum, 1f / adjacency[v].Length);
                }
            }

            for (int g = 0; g < count; g++)
            {
                if (weights[g] == null)
                {
                    weights[g] = new float[boneCount];
                }
            }

            return unknown.Count;
        }

        private static void Smooth(float[][] weights, int[][] adjacency, int iterations)
        {
            int count = weights.Length;
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                var next = new float[count][];
                for (int v = 0; v < count; v++)
                {
                    if (adjacency[v].Length == 0)
                    {
                        next[v] = weights[v];
                        continue;
                    }

                    var average = new float[weights[v].Length];
                    foreach (int n in adjacency[v])
                    {
                        Accumulate(average, weights[n], 1f / adjacency[v].Length);
                    }

                    next[v] = new float[weights[v].Length];
                    Accumulate(next[v], weights[v], 0.5f);
                    Accumulate(next[v], average, 0.5f);
                }

                Array.Copy(next, weights, count);
            }
        }

        /// <summary>Every vertex of a group follows the group's single strongest bone.</summary>
        private static void MakeRigid(float[][] weights, int[] group, int groupCount, Body body)
        {
            int boneCount = body.Bones.Count;
            var totals = new float[groupCount][];
            for (int i = 0; i < groupCount; i++)
            {
                totals[i] = new float[boneCount];
            }

            for (int v = 0; v < weights.Length; v++)
            {
                for (int b = 0; b < boneCount; b++)
                {
                    totals[group[v]][body.Effective[b]] += weights[v][b];
                }
            }

            var dominant = totals.Select(t =>
            {
                int best = body.RootBoneIndex;
                for (int b = 0; b < t.Length; b++)
                {
                    if (t[b] > t[best])
                    {
                        best = b;
                    }
                }

                return best;
            }).ToArray();

            for (int v = 0; v < weights.Length; v++)
            {
                weights[v] = new float[boneCount];
                weights[v][dominant[group[v]]] = 1f;
            }
        }

        private static float[] Finalise(float[] weights, Body body, int maxInfluences)
        {
            var credited = new float[weights.Length];
            for (int b = 0; b < weights.Length; b++)
            {
                credited[body.Effective[b]] += weights[b];
            }

            int[] strongest = Enumerable.Range(0, credited.Length)
                .Where(b => credited[b] > 1e-4f)
                .OrderByDescending(b => credited[b])
                .Take(maxInfluences)
                .ToArray();

            var result = new float[weights.Length];
            float total = strongest.Sum(b => credited[b]);
            if (total <= 0f)
            {
                result[body.RootBoneIndex] = 1f;
                return result;
            }

            foreach (int b in strongest)
            {
                result[b] = credited[b] / total;
            }

            return result;
        }

        private static void Accumulate(float[] into, float[] values, float factor)
        {
            for (int i = 0; i < into.Length; i++)
            {
                into[i] += values[i] * factor;
            }
        }

        private static float[] Scale(float[] values, float factor)
        {
            for (int i = 0; i < values.Length; i++)
            {
                values[i] *= factor;
            }

            return values;
        }

        // ------------------------------------------------------------------------------------------------
        // Output
        // ------------------------------------------------------------------------------------------------

        /// <summary>
        /// Writes bone weights and bind poses into the mesh. Bind poses are measured in the same pose the
        /// weights were copied in, so the prop sits exactly where it was placed until the bones move.
        /// </summary>
        private static void ApplySkin(Mesh mesh, Body body, SkinResult skin, Matrix4x4 placement)
        {
            var compact = new Dictionary<int, int>();
            for (int i = 0; i < skin.UsedBones.Length; i++)
            {
                compact.Add(skin.UsedBones[i], i);
            }

            var boneWeights = new BoneWeight[mesh.vertexCount];
            for (int v = 0; v < boneWeights.Length; v++)
            {
                float[] w = skin.Weights[skin.Weld[v]];
                var top = Enumerable.Range(0, w.Length)
                    .Where(b => w[b] > 0f)
                    .OrderByDescending(b => w[b])
                    .Take(4)
                    .ToArray();

                var weight = new BoneWeight();
                if (top.Length > 0) { weight.boneIndex0 = compact[top[0]]; weight.weight0 = w[top[0]]; }
                if (top.Length > 1) { weight.boneIndex1 = compact[top[1]]; weight.weight1 = w[top[1]]; }
                if (top.Length > 2) { weight.boneIndex2 = compact[top[2]]; weight.weight2 = w[top[2]]; }
                if (top.Length > 3) { weight.boneIndex3 = compact[top[3]]; weight.weight3 = w[top[3]]; }
                boneWeights[v] = weight;
            }

            mesh.bindposes = skin.UsedBones.Select(b => body.Pose[b].inverse * placement).ToArray();
            mesh.boneWeights = boneWeights;
            mesh.RecalculateBounds();
        }

        private static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
        {
            Vector3 min = bounds.min, max = bounds.max;
            var result = new Bounds(matrix.MultiplyPoint3x4(min), Vector3.zero);
            for (int i = 1; i < 8; i++)
            {
                result.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(
                    (i & 1) != 0 ? max.x : min.x,
                    (i & 2) != 0 ? max.y : min.y,
                    (i & 4) != 0 ? max.z : min.z)));
            }

            return result;
        }

        private static Bounds PaddedBounds(Bounds bounds, float fraction)
        {
            bounds.Expand(bounds.size.magnitude * fraction);
            return bounds;
        }

        // ------------------------------------------------------------------------------------------------
        // Closest point on the body surface
        // ------------------------------------------------------------------------------------------------

        /// <summary>Uniform grid over the body's triangles for closest-point queries.</summary>
        private sealed class TriangleGrid
        {
            private readonly Vector3[] _vertices;
            private readonly int[] _triangles;
            private readonly Vector3 _min;
            private readonly float _cell;
            private readonly int _nx, _ny, _nz;
            private readonly List<int>[] _cells;

            public TriangleGrid(Vector3[] vertices, int[] triangles)
            {
                _vertices = vertices;
                _triangles = triangles;

                var bounds = new Bounds(vertices[0], Vector3.zero);
                foreach (Vector3 v in vertices)
                {
                    bounds.Encapsulate(v);
                }

                bounds.Expand(0.001f);
                _min = bounds.min;
                float extent = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
                _cell = Mathf.Max(extent / 32f, 1e-4f);
                _nx = Mathf.Max(1, Mathf.CeilToInt(bounds.size.x / _cell));
                _ny = Mathf.Max(1, Mathf.CeilToInt(bounds.size.y / _cell));
                _nz = Mathf.Max(1, Mathf.CeilToInt(bounds.size.z / _cell));
                _cells = new List<int>[_nx * _ny * _nz];

                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    Vector3 a = vertices[triangles[t]], b = vertices[triangles[t + 1]], c = vertices[triangles[t + 2]];
                    Vector3Int lo = CellOf(Vector3.Min(a, Vector3.Min(b, c)));
                    Vector3Int hi = CellOf(Vector3.Max(a, Vector3.Max(b, c)));
                    for (int x = lo.x; x <= hi.x; x++)
                    for (int y = lo.y; y <= hi.y; y++)
                    for (int z = lo.z; z <= hi.z; z++)
                    {
                        int index = x + _nx * (y + _ny * z);
                        (_cells[index] ?? (_cells[index] = new List<int>())).Add(t / 3);
                    }
                }
            }

            /// <summary>Index of the closest triangle (or -1), with the barycentric weights of the closest point on it.</summary>
            public int Closest(Vector3 p, out Vector3 bary, out float distance)
            {
                Vector3Int c = CellOf(p);
                float best = float.MaxValue;
                int bestTriangle = -1;
                bary = Vector3.zero;
                int maxRing = Mathf.Max(_nx, Mathf.Max(_ny, _nz));

                for (int r = 0; r <= maxRing; r++)
                {
                    for (int x = c.x - r; x <= c.x + r; x++)
                    for (int y = c.y - r; y <= c.y + r; y++)
                    for (int z = c.z - r; z <= c.z + r; z++)
                    {
                        if (Mathf.Max(Mathf.Abs(x - c.x), Mathf.Max(Mathf.Abs(y - c.y), Mathf.Abs(z - c.z))) != r ||
                            x < 0 || y < 0 || z < 0 || x >= _nx || y >= _ny || z >= _nz)
                        {
                            continue;
                        }

                        List<int> cell = _cells[x + _nx * (y + _ny * z)];
                        if (cell == null)
                        {
                            continue;
                        }

                        foreach (int t in cell)
                        {
                            Vector3 candidateBary;
                            Vector3 point = ClosestPointOnTriangle(p,
                                _vertices[_triangles[t * 3]], _vertices[_triangles[t * 3 + 1]], _vertices[_triangles[t * 3 + 2]],
                                out candidateBary);
                            float d = (point - p).sqrMagnitude;
                            if (d < best && !float.IsNaN(d))
                            {
                                best = d;
                                bestTriangle = t;
                                bary = candidateBary;
                            }
                        }
                    }

                    // Every cell not yet searched is at least r cells away from p.
                    float reach = r * _cell;
                    if (bestTriangle >= 0 && best <= reach * reach)
                    {
                        break;
                    }
                }

                distance = bestTriangle >= 0 ? Mathf.Sqrt(best) : float.MaxValue;
                return bestTriangle;
            }

            private Vector3Int CellOf(Vector3 p)
            {
                return new Vector3Int(
                    Mathf.Clamp(Mathf.FloorToInt((p.x - _min.x) / _cell), 0, _nx - 1),
                    Mathf.Clamp(Mathf.FloorToInt((p.y - _min.y) / _cell), 0, _ny - 1),
                    Mathf.Clamp(Mathf.FloorToInt((p.z - _min.z) / _cell), 0, _nz - 1));
            }

            /// <summary>Ericson, Real-Time Collision Detection, 5.1.5.</summary>
            private static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 bary)
            {
                Vector3 ab = b - a, ac = c - a, ap = p - a;
                float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
                if (d1 <= 0f && d2 <= 0f)
                {
                    bary = new Vector3(1f, 0f, 0f);
                    return a;
                }

                Vector3 bp = p - b;
                float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
                if (d3 >= 0f && d4 <= d3)
                {
                    bary = new Vector3(0f, 1f, 0f);
                    return b;
                }

                float vc = d1 * d4 - d3 * d2;
                if (vc <= 0f && d1 >= 0f && d3 <= 0f)
                {
                    float v = d1 / (d1 - d3);
                    bary = new Vector3(1f - v, v, 0f);
                    return a + v * ab;
                }

                Vector3 cp = p - c;
                float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
                if (d6 >= 0f && d5 <= d6)
                {
                    bary = new Vector3(0f, 0f, 1f);
                    return c;
                }

                float vb = d5 * d2 - d1 * d6;
                if (vb <= 0f && d2 >= 0f && d6 <= 0f)
                {
                    float w = d2 / (d2 - d6);
                    bary = new Vector3(1f - w, 0f, w);
                    return a + w * ac;
                }

                float va = d3 * d6 - d5 * d4;
                if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f)
                {
                    float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                    bary = new Vector3(0f, 1f - w, w);
                    return b + w * (c - b);
                }

                float denominator = 1f / (va + vb + vc);
                float v2 = vb * denominator, w2 = vc * denominator;
                bary = new Vector3(1f - v2 - w2, v2, w2);
                return a + ab * v2 + ac * w2;
            }
        }
    }
}
