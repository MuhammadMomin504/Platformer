using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CharacterCustomisationPotionRush
{
    /// <summary>
    /// Moves, turns or scales an auto-skinned prop that a character already wears, by typed amounts in the
    /// character's own axes (+Y up, +Z forward, +X the character's right; units of the character before any
    /// scale on its root). Rotation and scale turn around the prop's own centre. While the values change, a preview
    /// copy of the prop shows the result on the posed character (its bind poses are offset); the worn prop is
    /// hidden meanwhile and nothing is saved until <see cref="Apply"/>, which records the new placement in the
    /// prop's auto-skin settings and re-skins it there. The preview is never saved with the scene.
    /// </summary>
    [Serializable]
    public class CharacterCustomisationPotionRushPropAdjuster
    {
        /// <summary>How far to move the prop from where it is now.</summary>
        public Vector3 Move;

        /// <summary>How much to turn the prop around its centre, in degrees.</summary>
        public Vector3 Rotate;

        /// <summary>How much to scale the prop around its centre. One is unchanged.</summary>
        public Vector3 Scale = Vector3.one;

        [SerializeField] private string _propName;
        [SerializeField] private GameObject _target;
        [SerializeField] private SkinnedMeshRenderer _worn;
        [SerializeField] private GameObject _preview;
        [SerializeField] private Mesh _previewMesh;
        [SerializeField] private Vector3 _centre;
        [SerializeField] private Matrix4x4 _lastOffset;

        public string PropName { get { return _propName; } }

        public bool IsActive
        {
            get { return _worn != null && _preview != null && _previewMesh != null; }
        }

        /// <summary>
        /// Starts adjusting <paramref name="entry"/> on <paramref name="target"/>. Returns null, with the reason in
        /// <paramref name="message"/>, when the prop cannot be adjusted.
        /// </summary>
        public static CharacterCustomisationPotionRushPropAdjuster Begin(
            GameObject target, CharacterPropLibraryEntry entry, out string message)
        {
            message = null;
            if (target == null || entry == null)
            {
                message = "Pick a character and a prop to adjust.";
                return null;
            }

            if (!CharacterCustomisationPotionRushAutoSkinner.IsAutoSkinned(entry) || entry.SourceAsset == null)
            {
                message = string.Format("'{0}' was not auto-skinned from a mesh in the project, so it cannot be re-skinned in a new place.", entry.Name);
                return null;
            }

            SkinnedMeshRenderer worn = target.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(r => r.name == entry.Name && r.sharedMesh != null);
            if (worn == null)
            {
                message = string.Format("'{0}' is not worn by '{1}'. Apply it first, then adjust it.", entry.Name, target.name);
                return null;
            }

            Mesh mesh = worn.sharedMesh;
            if (mesh.bindposes.Length == 0 || worn.bones.Length != mesh.bindposes.Length || worn.bones.Any(b => b == null))
            {
                message = string.Format("'{0}' has no complete set of bones to move it with.", entry.Name);
                return null;
            }

            var adjuster = new CharacterCustomisationPotionRushPropAdjuster
            {
                _propName = entry.Name,
                _target = target,
                _worn = worn,
                _centre = mesh.bounds.center,
                _lastOffset = Matrix4x4.zero
            };

            adjuster._previewMesh = UnityEngine.Object.Instantiate(mesh);
            adjuster._previewMesh.name = mesh.name + " (adjusting)";
            adjuster._previewMesh.hideFlags = HideFlags.DontSave;

            adjuster._preview = new GameObject(entry.Name + " (adjusting, not saved)");
            adjuster._preview.hideFlags = HideFlags.DontSave;
            adjuster._preview.layer = worn.gameObject.layer;
            adjuster._preview.transform.SetParent(worn.transform.parent, false);
            adjuster._preview.transform.localPosition = worn.transform.localPosition;
            adjuster._preview.transform.localRotation = worn.transform.localRotation;
            adjuster._preview.transform.localScale = worn.transform.localScale;
            var preview = adjuster._preview.AddComponent<SkinnedMeshRenderer>();
            preview.sharedMesh = adjuster._previewMesh;
            preview.bones = worn.bones;
            preview.rootBone = worn.rootBone;
            preview.sharedMaterials = worn.sharedMaterials;
            preview.quality = worn.quality;
            preview.updateWhenOffscreen = true;

            worn.enabled = false;
            adjuster.Refresh();
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.Frame(worn.bounds, false);
            }

            return adjuster;
        }

        /// <summary>The typed move, turn and scale as one transform in the prop's own (modelled) space.</summary>
        public Matrix4x4 Offset
        {
            get
            {
                Vector3 scale = new Vector3(
                    Mathf.Approximately(Scale.x, 0f) ? 1f : Scale.x,
                    Mathf.Approximately(Scale.y, 0f) ? 1f : Scale.y,
                    Mathf.Approximately(Scale.z, 0f) ? 1f : Scale.z);
                return Matrix4x4.Translate(_centre + Move) *
                       Matrix4x4.Rotate(Quaternion.Euler(Rotate)) *
                       Matrix4x4.Scale(scale) *
                       Matrix4x4.Translate(-_centre);
            }
        }

        /// <summary>Shows the typed values on the preview. Returns whether anything changed.</summary>
        public bool Refresh()
        {
            if (!IsActive)
            {
                return false;
            }

            Matrix4x4 offset = Offset;
            if (offset == _lastOffset)
            {
                return false;
            }

            _lastOffset = offset;
            Matrix4x4[] bindposes = _worn.sharedMesh.bindposes;
            for (int i = 0; i < bindposes.Length; i++)
            {
                bindposes[i] = bindposes[i] * offset;
            }

            _previewMesh.bindposes = bindposes;
            return true;
        }

        /// <summary>Back to no change.</summary>
        public void ResetValues()
        {
            Move = Vector3.zero;
            Rotate = Vector3.zero;
            Scale = Vector3.one;
            Refresh();
        }

        /// <summary>
        /// Saves the new placement into the prop's auto-skin settings, re-skins it there (weights are copied from
        /// the body at its new place) and puts it back on the character. Ends the adjustment.
        /// </summary>
        public string Apply(ref CharacterPropLibrary library, CharacterSwapOptions options)
        {
            if (!IsActive)
            {
                End();
                return "Nothing to apply.";
            }

            CharacterPropLibraryEntry entry = library != null
                ? library.Props.FirstOrDefault(p => p != null && p.Name == _propName)
                : null;
            if (entry == null || entry.SourceAsset == null)
            {
                End();
                return string.Format("'{0}' is no longer in the prop library.", _propName);
            }

            Matrix4x4 offset = Offset;
            GameObject target = _target;
            End();

            AutoSkinSettings settings = CharacterCustomisationPotionRushAutoSkinner.LoadSettings(entry.SourceAsset);
            Matrix4x4 placement = offset * settings.Placement;
            settings.Position = placement.GetColumn(3);
            settings.Rotation = placement.rotation;
            settings.Scale = placement.lossyScale;
            settings.Sanitise();
            CharacterCustomisationPotionRushAutoSkinner.SaveSettings(entry.SourceAsset, settings);

            string report;
            CharacterPropLibraryEntry baked = CharacterCustomisationPotionRushAutoSkinner.Bake(ref library, entry.SourceAsset, settings, out report);
            if (baked == null)
            {
                return report;
            }

            if (target != null && CharacterCustomisationPotionRushSwapper.AttachLibrarySkinnedProp(target, baked, options) != null)
            {
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(target.scene);
                report += string.Format("\nMoved and re-skinned on '{0}'.", target.name);
            }

            return report;
        }

        /// <summary>Throws the preview away and shows the worn prop again, unchanged.</summary>
        public void End()
        {
            if (_worn != null)
            {
                _worn.enabled = true;
            }

            if (_preview != null)
            {
                UnityEngine.Object.DestroyImmediate(_preview);
            }

            if (_previewMesh != null)
            {
                UnityEngine.Object.DestroyImmediate(_previewMesh);
            }

            _preview = null;
            _previewMesh = null;
        }

        /// <summary>
        /// The worn prop is hidden while adjusting; make sure a scene saved meanwhile still shows it.
        /// </summary>
        public void ShowWornWhileSaving(bool saving)
        {
            if (_worn != null && IsActive)
            {
                _worn.enabled = saving;
            }
        }
    }
}
