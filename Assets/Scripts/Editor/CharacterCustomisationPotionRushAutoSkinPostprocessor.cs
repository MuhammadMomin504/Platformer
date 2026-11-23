using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CharacterCustomisationPotionRush
{
    /// <summary>
    /// Watches <see cref="CharacterCustomisationPotionRushAutoSkinner.DropFolderPath"/>: any static mesh FBX
    /// imported or re-imported there is auto-skinned to the base character and added to the prop library,
    /// and deleting the FBX takes its entry out of the library again.
    /// </summary>
    public class CharacterCustomisationPotionRushAutoSkinPostprocessor : AssetPostprocessor
    {
        private static readonly HashSet<string> PendingBakes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _pendingPrune;

        /// <summary>
        /// A prop is just a mesh: on first import it gets no rig and no animation, so artists never have to
        /// touch the import settings. Later changes made in the Inspector are left alone.
        /// </summary>
        private void OnPreprocessModel()
        {
            if (!CharacterCustomisationPotionRushAutoSkinner.IsInDropFolder(assetPath) || !assetImporter.importSettingsMissing)
            {
                return;
            }

            var importer = assetImporter as ModelImporter;
            if (importer == null)
            {
                return;
            }

            importer.animationType = ModelImporterAnimationType.None;
            importer.importAnimation = false;
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            foreach (string path in importedAssets.Concat(movedAssets))
            {
                if (IsDropFolderModel(path) && !CharacterCustomisationPotionRushAutoSkinner.IsReimportSuppressed(path))
                {
                    PendingBakes.Add(path);
                }
            }

            if (deletedAssets.Concat(movedFromAssetPaths).Any(IsDropFolderModel))
            {
                _pendingPrune = true;
            }

            if (PendingBakes.Count > 0 || _pendingPrune)
            {
                // Baking writes assets, which must not happen in the middle of an import.
                EditorApplication.delayCall -= Flush;
                EditorApplication.delayCall += Flush;
            }
        }

        private static void Flush()
        {
            List<string> paths = PendingBakes.ToList();
            PendingBakes.Clear();
            bool prune = _pendingPrune;
            _pendingPrune = false;

            CharacterPropLibrary library = AssetDatabase.LoadAssetAtPath<CharacterPropLibrary>(
                CharacterCustomisationPotionRushPropExtractor.LibraryAssetPath);

            foreach (string path in paths)
            {
                var prop = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prop == null)
                {
                    continue;
                }

                string report;
                CharacterPropLibraryEntry entry = CharacterCustomisationPotionRushAutoSkinner.Bake(
                    ref library, prop, CharacterCustomisationPotionRushAutoSkinner.LoadSettings(prop), out report);
                if (entry != null)
                {
                    Debug.Log("[Auto-skin] " + report, prop);
                }
                else
                {
                    Debug.LogWarning("[Auto-skin] " + report, prop);
                }
            }

            if (prune && library != null)
            {
                int removed = CharacterCustomisationPotionRushAutoSkinner.PruneMissingSources(library);
                if (removed > 0)
                {
                    Debug.Log(string.Format("[Auto-skin] Removed {0} prop(s) whose FBX was deleted from the library.", removed));
                }
            }
        }

        private static bool IsDropFolderModel(string path)
        {
            if (!CharacterCustomisationPotionRushAutoSkinner.IsInDropFolder(path))
            {
                return false;
            }

            string extension = Path.GetExtension(path).ToLowerInvariant();
            return extension == ".fbx" || extension == ".obj";
        }
    }
}
