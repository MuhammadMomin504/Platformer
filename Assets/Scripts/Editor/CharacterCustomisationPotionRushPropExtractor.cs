using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CharacterCustomisationPotionRush
{
    public static class CharacterCustomisationPotionRushPropExtractor
    {
        public const string LibraryFolderPath = "Assets/Art/Characters/CharacterCustomisationPotionRushProps";
        public const string PrefabFolderPath = LibraryFolderPath + "/Prefabs";
        public const string MeshFolderPath = LibraryFolderPath + "/Meshes";
        public const string LibraryAssetPath = LibraryFolderPath + "/CharacterCustomisationPotionRushPropLibrary.asset";

        /// <summary>
        /// Source recorded for props added by hand, so re-extracting the reference model never removes them.
        /// </summary>
        public const string AddedPropSource = "Added prop";

        /// <summary>
        /// Source recorded for static meshes skinned by <see cref="CharacterCustomisationPotionRushAutoSkinner"/>.
        /// Like hand-added props, re-extracting the reference model never removes them.
        /// </summary>
        public const string AutoSkinnedSource = "Auto-skinned";

        /// <summary>
        /// Extracts the props of the character model selected in the Project window, or of the library's base
        /// character when no model is selected.
        /// </summary>
        [MenuItem("Tools/Character Customisation Potion Rush/Extract Props From Character Model")]
        public static void ExtractFromReferenceFbx()
        {
            var selected = Selection.activeObject as GameObject;
            GameObject model = selected != null && EditorUtility.IsPersistent(selected)
                ? selected.transform.root.gameObject
                : AssetDatabase.LoadAssetAtPath<CharacterPropLibrary>(LibraryAssetPath)?.BaseCharacter;
            if (model == null)
            {
                EditorUtility.DisplayDialog(
                    "Character Prop Extraction",
                    "Select a character model in the Project window first.",
                    "OK");
                return;
            }

            CharacterPropLibrary library = Extract(AssetDatabase.GetAssetPath(model));
            if (library != null)
            {
                Selection.activeObject = library;
                EditorGUIUtility.PingObject(library);
            }
        }

        public static CharacterPropLibrary Extract(string sourceModelPath)
        {
            GameObject sourceModel = AssetDatabase.LoadAssetAtPath<GameObject>(sourceModelPath);
            if (sourceModel == null)
            {
                EditorUtility.DisplayDialog(
                    "Character Prop Extraction",
                    string.Format("Could not load the reference model at '{0}'.", sourceModelPath),
                    "OK");
                return null;
            }

            List<Transform> propRoots = CharacterCustomisationPotionRushSwapper.FindRigidPropRoots(sourceModel);
            List<SkinnedMeshRenderer> skinnedProps = sourceModel
                .GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(renderer => renderer.sharedMesh != null && IsOptionalSkinnedProp(renderer.name))
                .ToList();
            if (propRoots.Count == 0 && skinnedProps.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    "Character Prop Extraction",
                    string.Format("No rigid props or optional skinned props were found in '{0}'.", sourceModel.name),
                    "OK");
                return null;
            }

            EnsureFolder(LibraryFolderPath);
            EnsureFolder(PrefabFolderPath);
            EnsureFolder(MeshFolderPath);

            CharacterPropLibrary library = LoadOrCreateLibrary();

            Undo.RecordObject(library, "Extract character props");

            // Only this model's own entries are refreshed; clothing added from other models stays in the
            // library so a re-extract never wipes the user's wardrobe.
            library.Props.RemoveAll(entry => entry == null ||
                                             string.IsNullOrEmpty(entry.SourceModelName) ||
                                             entry.SourceModelName == sourceModel.name);

            HashSet<Transform> sourceBones = CollectBones(sourceModel);
            foreach (Transform prop in propRoots)
            {
                Matrix4x4 offset = GetOffsetFromAnchor(prop, sourceModel.transform, sourceBones, out Transform anchor);
                string prefabPath = string.Format("{0}/{1}.prefab", PrefabFolderPath, MakeSafeFileName(prop.name));
                GameObject prefab = SavePropPrefab(prop, prefabPath);
                if (prefab == null)
                {
                    continue;
                }

                library.Props.Add(new CharacterPropLibraryEntry
                {
                    Name = prop.name,
                    Prefab = prefab,
                    AttachBoneName = anchor != null ? anchor.name : string.Empty,
                    SourceModelName = sourceModel.name,
                    LocalPosition = offset.GetColumn(3),
                    LocalRotation = offset.rotation,
                    LocalScale = offset.lossyScale
                });
            }

            foreach (SkinnedMeshRenderer renderer in skinnedProps)
            {
                CharacterPropLibraryEntry entry = BuildSkinnedEntry(renderer, sourceModel.name);
                if (entry != null)
                {
                    library.Props.Add(entry);
                }
            }

            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return library;
        }

        [MenuItem("Tools/Character Customisation Potion Rush/Add Clothing From Selected Model")]
        private static void AddClothingFromSelection()
        {
            var model = Selection.activeObject as GameObject;
            if (model == null)
            {
                EditorUtility.DisplayDialog(
                    "Character Clothing",
                    "Select a model or prefab that contains the garment's Skinned Mesh Renderer first.",
                    "OK");
                return;
            }

            CharacterPropLibrary library = AddSkinnedGarments(LoadOrCreateLibrary(), model);
            if (library != null)
            {
                Selection.activeObject = library;
                EditorGUIUtility.PingObject(library);
            }
        }

        /// <summary>
        /// Adds every skinned mesh of <paramref name="model"/> to the library as clothing, so a robe or any
        /// other garment authored on its own rig can be offered alongside the rigid accessories. Existing
        /// entries of the same name are refreshed rather than duplicated.
        /// </summary>
        public static CharacterPropLibrary AddSkinnedGarments(CharacterPropLibrary library, GameObject model)
        {
            if (model == null)
            {
                return library;
            }

            if (library == null)
            {
                library = LoadOrCreateLibrary();
            }

            List<SkinnedMeshRenderer> garments = model
                .GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(renderer => renderer.sharedMesh != null)
                .ToList();

            if (garments.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    "Character Clothing",
                    string.Format("'{0}' has no Skinned Mesh Renderer to add as clothing.", model.name),
                    "OK");
                return library;
            }

            EnsureFolder(LibraryFolderPath);
            EnsureFolder(MeshFolderPath);

            Undo.RecordObject(library, "Add character clothing");

            foreach (SkinnedMeshRenderer renderer in garments)
            {
                CharacterPropLibraryEntry entry = BuildSkinnedEntry(renderer, model.name);
                if (entry == null)
                {
                    continue;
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
            }

            EditorUtility.SetDirty(library);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return library;
        }

        /// <summary>
        /// Adds a rigid accessory that no model carries (a staff, glasses, wings...) to the library. It is saved
        /// as its own prefab and attached to <paramref name="boneName"/> at the given offset whenever it is ticked.
        /// An existing entry of the same name is replaced.
        /// </summary>
        public static CharacterPropLibrary AddRigidProp(
            CharacterPropLibrary library,
            GameObject source,
            string boneName,
            Vector3 localPosition,
            Quaternion localRotation,
            Vector3 localScale)
        {
            if (source == null || string.IsNullOrEmpty(boneName))
            {
                return library;
            }

            if (source.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
            {
                EditorUtility.DisplayDialog(
                    "Character Prop",
                    string.Format("'{0}' is skinned. Use 'Add clothing' for garments that deform with the body.", source.name),
                    "OK");
                return library;
            }

            bool hasMesh = source.GetComponentsInChildren<MeshFilter>(true)
                .Any(filter => filter.sharedMesh != null && filter.GetComponent<MeshRenderer>() != null);
            if (!hasMesh)
            {
                EditorUtility.DisplayDialog(
                    "Character Prop",
                    string.Format("'{0}' has no Mesh Renderer to add as a prop.", source.name),
                    "OK");
                return library;
            }

            if (library == null)
            {
                library = LoadOrCreateLibrary();
            }

            EnsureFolder(LibraryFolderPath);
            EnsureFolder(PrefabFolderPath);

            string prefabPath = string.Format("{0}/{1}.prefab", PrefabFolderPath, MakeSafeFileName(source.name));
            GameObject prefab = SavePropPrefab(source.transform, prefabPath);
            if (prefab == null)
            {
                return library;
            }

            Undo.RecordObject(library, "Add character prop");

            var entry = new CharacterPropLibraryEntry
            {
                Name = source.name,
                Prefab = prefab,
                AttachBoneName = boneName,
                SourceModelName = AddedPropSource,
                LocalPosition = localPosition,
                LocalRotation = localRotation,
                LocalScale = localScale
            };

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
            return library;
        }

        public static CharacterPropLibrary LoadOrCreateLibrary()
        {
            CharacterPropLibrary library = AssetDatabase.LoadAssetAtPath<CharacterPropLibrary>(LibraryAssetPath);
            if (library != null)
            {
                return library;
            }

            EnsureFolder(LibraryFolderPath);
            library = ScriptableObject.CreateInstance<CharacterPropLibrary>();
            AssetDatabase.CreateAsset(library, LibraryAssetPath);
            return library;
        }

        /// <summary>
        /// Records everything needed to rebuild a garment on another skeleton: its mesh, materials, the
        /// bone names it is skinned to and each bone's ancestor chain, plus where it sits relative to its
        /// root bone so it lands in the right place on the body.
        /// </summary>
        private static CharacterPropLibraryEntry BuildSkinnedEntry(SkinnedMeshRenderer renderer, string sourceModelName)
        {
            Transform rootBone = renderer.rootBone != null
                ? renderer.rootBone
                : renderer.bones.FirstOrDefault(bone => bone != null);
            if (rootBone == null)
            {
                Debug.LogWarning(string.Format(
                    "Skipping skinned prop '{0}' because it has no root bone.",
                    renderer.name), renderer);
                return null;
            }

            string meshPath = string.Format(
                "{0}/{1}.asset",
                MeshFolderPath,
                MakeSafeFileName(renderer.sharedMesh.name));
            Mesh meshAsset = SaveMeshAsset(renderer.sharedMesh, meshPath);
            if (meshAsset == null)
            {
                return null;
            }

            Matrix4x4 offset = rootBone.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
            return new CharacterPropLibraryEntry
            {
                Name = renderer.name,
                IsSkinnedMesh = true,
                SkinnedMesh = meshAsset,
                Materials = renderer.sharedMaterials,
                BoneNames = renderer.bones
                    .Select(bone => bone != null ? bone.name : string.Empty)
                    .ToArray(),
                BoneParentNames = renderer.bones
                    .Select(DescribeAncestors)
                    .ToArray(),
                RootBoneName = rootBone.name,
                AttachBoneName = rootBone.name,
                SourceModelName = sourceModelName,
                LocalPosition = offset.GetColumn(3),
                LocalRotation = offset.rotation,
                LocalScale = offset.lossyScale,
                LocalBounds = renderer.localBounds,
                Quality = renderer.quality,
                UpdateWhenOffscreen = renderer.updateWhenOffscreen,
                SkinnedMotionVectors = renderer.skinnedMotionVectors
            };
        }

        internal static string DescribeAncestors(Transform bone)
        {
            if (bone == null)
            {
                return string.Empty;
            }

            var names = new List<string>();
            for (Transform parent = bone.parent; parent != null; parent = parent.parent)
            {
                names.Add(parent.name);
            }

            return string.Join("/", names.ToArray());
        }

        private static HashSet<Transform> CollectBones(GameObject model)
        {
            var bones = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer.bones != null)
                {
                    foreach (Transform bone in renderer.bones)
                    {
                        if (bone != null)
                        {
                            bones.Add(bone);
                        }
                    }
                }

                if (renderer.rootBone != null)
                {
                    bones.Add(renderer.rootBone);
                }
            }

            return bones;
        }

        private static Matrix4x4 GetOffsetFromAnchor(
            Transform prop,
            Transform modelRoot,
            HashSet<Transform> sourceBones,
            out Transform anchor)
        {
            Matrix4x4 offset = Matrix4x4.TRS(prop.localPosition, prop.localRotation, prop.localScale);
            anchor = prop.parent;
            while (anchor != null && anchor != modelRoot && !sourceBones.Contains(anchor))
            {
                offset = Matrix4x4.TRS(anchor.localPosition, anchor.localRotation, anchor.localScale) * offset;
                anchor = anchor.parent;
            }

            if (anchor == modelRoot)
            {
                anchor = null;
            }

            return offset;
        }

        private static GameObject SavePropPrefab(Transform source, string assetPath)
        {
            GameObject instance = UnityEngine.Object.Instantiate(source.gameObject);
            instance.name = source.name;
            instance.transform.SetParent(null, false);
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale = Vector3.one;

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(instance, assetPath);
            UnityEngine.Object.DestroyImmediate(instance);
            return prefab;
        }

        internal static Mesh SaveMeshAsset(Mesh source, string assetPath)
        {
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                // Overwritten through the Mesh API, not EditorUtility.CopySerialized: CopySerialized leaves the
                // mesh's GPU buffers stale, so a re-baked skinned prop draws nothing (or spikes) until restart.
                CopyMeshData(source, existing);
                EditorUtility.SetDirty(existing);
                return existing;
            }

            Mesh copy = UnityEngine.Object.Instantiate(source);
            copy.name = source.name;
            AssetDatabase.CreateAsset(copy, assetPath);
            return AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
        }

        /// <summary>
        /// Replaces everything in <paramref name="target"/> with the contents of <paramref name="source"/>,
        /// keeping the target object (and so every reference to the asset) alive.
        /// </summary>
        private static void CopyMeshData(Mesh source, Mesh target)
        {
            target.Clear();
            target.ClearBlendShapes();
            target.indexFormat = source.indexFormat;

            target.SetVertices(source.vertices);
            if (source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal))
            {
                target.SetNormals(source.normals);
            }

            if (source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Tangent))
            {
                target.SetTangents(source.tangents);
            }

            if (source.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color))
            {
                target.SetColors(source.colors32);
            }

            for (int channel = 0; channel < 8; channel++)
            {
                var attribute = UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel;
                if (!source.HasVertexAttribute(attribute))
                {
                    continue;
                }

                switch (source.GetVertexAttributeDimension(attribute))
                {
                    case 2:
                        var uv2 = new List<Vector2>();
                        source.GetUVs(channel, uv2);
                        target.SetUVs(channel, uv2);
                        break;
                    case 3:
                        var uv3 = new List<Vector3>();
                        source.GetUVs(channel, uv3);
                        target.SetUVs(channel, uv3);
                        break;
                    default:
                        var uv4 = new List<Vector4>();
                        source.GetUVs(channel, uv4);
                        target.SetUVs(channel, uv4);
                        break;
                }
            }

            target.subMeshCount = source.subMeshCount;
            for (int sub = 0; sub < source.subMeshCount; sub++)
            {
                target.SetIndices(source.GetIndices(sub), source.GetTopology(sub), sub, false, (int)source.GetBaseVertex(sub));
            }

            target.bindposes = source.bindposes;
            var bonesPerVertex = source.GetBonesPerVertex();
            if (bonesPerVertex.Length > 0)
            {
                target.SetBoneWeights(bonesPerVertex, source.GetAllBoneWeights());
            }

            var deltaVertices = new Vector3[source.vertexCount];
            var deltaNormals = new Vector3[source.vertexCount];
            var deltaTangents = new Vector3[source.vertexCount];
            for (int shape = 0; shape < source.blendShapeCount; shape++)
            {
                string shapeName = source.GetBlendShapeName(shape);
                for (int frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
                {
                    source.GetBlendShapeFrameVertices(shape, frame, deltaVertices, deltaNormals, deltaTangents);
                    target.AddBlendShapeFrame(shapeName, source.GetBlendShapeFrameWeight(shape, frame),
                        deltaVertices, deltaNormals, deltaTangents);
                }
            }

            target.RecalculateBounds();
        }

        internal static bool IsOptionalSkinnedProp(string rendererName)
        {
            string name = rendererName.Trim().ToLowerInvariant();
            return name != "arms" && name != "head" && name != "legs" &&
                   name != "torso" && name != "body" && name != "character";
        }

        internal static void EnsureFolder(string folderPath)
        {
            string[] parts = folderPath.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }

                current = next;
            }
        }

        internal static string MakeSafeFileName(string name)
        {
            string invalid = new string(Path.GetInvalidFileNameChars());
            return new string(name.Where(character => invalid.IndexOf(character) < 0).ToArray());
        }
    }
}
