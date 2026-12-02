using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CharacterCustomisationPotionRush
{
    /// <summary>
    /// Editor window for swapping a rigged character's model without rebuilding its Skinned Mesh Renderers.
    /// </summary>
    public class CharacterCustomisationPotionRushWindow : EditorWindow
    {
        private const string LibraryFolderKey = "CharacterCustomisationPotionRush.LibraryFolder";
        private const string DefaultLibraryFolder = "Assets/Art/Characters";

        [SerializeField] private GameObject _target;
        [SerializeField] private GameObject _model;
        [SerializeField] private CharacterPropLibrary _propLibrary;
        [SerializeField] private CharacterSwapOptions _options = new CharacterSwapOptions();
        [SerializeField] private string _libraryFolder = DefaultLibraryFolder;
        [SerializeField] private bool _swapOnSelect = true;
        [SerializeField] private bool _showOptions = true;
        [SerializeField] private bool _showProps = true;
        [SerializeField] private GameObject _clothingModel;
        [SerializeField] private GameObject _newProp;
        [SerializeField] private string _newPropBone = "Head_M";
        private string _propStatus;

        [SerializeField] private GameObject _autoSkinSource;
        [SerializeField] private GameObject _autoSkinBase;
        [SerializeField] private AutoSkinSettings _autoSkinSettings = new AutoSkinSettings();
        [SerializeField] private bool _showAutoSkinAdvanced;
        [SerializeField] private GameObject _placementGhost;
        [SerializeField] private GameObject _placementProp;
        private string _autoSkinStatus;
        private MessageType _autoSkinStatusType = MessageType.Info;

        [SerializeField] private CharacterCustomisationPotionRushPropAdjuster _adjuster;
        private string _adjustStatus;
        private MessageType _adjustStatusType = MessageType.Info;

        private readonly List<GameObject> _library = new List<GameObject>();
        private CharacterSwapPlan _plan;
        private CharacterSwapResult _lastResult;
        private Vector2 _scroll;
        private GUIStyle _tileStyle;

        [MenuItem("Tools/Open Character Customisation Tool")]
        public static void Open()
        {
            CharacterCustomisationPotionRushWindow window = GetWindow<CharacterCustomisationPotionRushWindow>("Character Customisation Potion Rush");
            window.minSize = new Vector2(360f, 420f);
            window.Show();
        }

        [MenuItem("Window/Character Customisation Potion Rush", false, 2010)]
        private static void OpenFromWindowMenu()
        {
            Open();
        }

        private void OnEnable()
        {
            _libraryFolder = EditorPrefs.GetString(LibraryFolderKey, DefaultLibraryFolder);
            if (_propLibrary == null)
            {
                _propLibrary = AssetDatabase.LoadAssetAtPath<CharacterPropLibrary>(
                    CharacterCustomisationPotionRushPropExtractor.LibraryAssetPath);
            }

            if (_target == null)
            {
                _target = FindCharacterIn(Selection.activeGameObject);
            }

            RefreshLibrary();
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorSceneManager.sceneSaved -= OnSceneSaved;
        }

        /// <summary>
        /// The placement stand-in and the adjustment preview are never saved, but they should not outlive the
        /// window either. OnDisable is not used for this because it also runs on every script reload.
        /// </summary>
        private void OnDestroy()
        {
            EndPlacement();
            EndAdjustment();
        }

        private bool Adjusting
        {
            get { return _adjuster != null && _adjuster.IsActive; }
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode && Adjusting)
            {
                EndAdjustment();
                _adjustStatus = "Adjustment cancelled for Play mode.";
                _adjustStatusType = MessageType.Info;
            }
        }

        private void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path)
        {
            if (Adjusting)
            {
                _adjuster.ShowWornWhileSaving(true);
            }
        }

        private void OnSceneSaved(UnityEngine.SceneManagement.Scene scene)
        {
            if (Adjusting)
            {
                _adjuster.ShowWornWhileSaving(false);
            }
        }

        private void EndAdjustment()
        {
            if (_adjuster != null)
            {
                _adjuster.End();
            }

            _adjuster = null;
            SceneView.RepaintAll();
        }

        private void OnUndoRedo()
        {
            _plan = null;
            Repaint();
        }

        private void OnSelectionChange()
        {
            GameObject character = FindCharacterIn(Selection.activeGameObject);
            if (character != null && character != _target)
            {
                _target = character;
                _plan = null;
                Repaint();
            }
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            DrawTargetSection();
            EditorGUILayout.Space();
            DrawLibrarySection();
            EditorGUILayout.Space();
            DrawOptionsSection();
            EditorGUILayout.Space();
            DrawPropsSection();
            EditorGUILayout.Space();
            DrawReportSection();
            EditorGUILayout.Space();
            DrawActionsSection();

            EditorGUILayout.EndScrollView();

            if (AssetPreview.IsLoadingAssetPreviews())
            {
                Repaint();
            }
        }

        private void DrawTargetSection()
        {
            EditorGUILayout.LabelField("Character", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            _target = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Target", "The rigged character in the scene whose meshes will be replaced."),
                _target, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                _plan = null;
            }

            if (_target == null)
            {
                EditorGUILayout.HelpBox("Select a character in the Hierarchy, or drag one into the Target field.", MessageType.Info);
                return;
            }

            var renderers = _target.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToList();
            Transform skeleton = CharacterCustomisationPotionRushSwapper.ResolveSkeletonRoot(_target.transform, renderers);
            int boneCount = skeleton != null ? skeleton.GetComponentsInChildren<Transform>(true).Length : 0;

            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.TextField("Skeleton root", skeleton != null ? skeleton.name : "not found");
                EditorGUILayout.TextField("Setup", string.Format("{0} skinned mesh(es), {1} bones", renderers.Count, boneCount));
                EditorGUILayout.TextField("Current model", DescribeCurrentModel(renderers));
            }
        }

        private void DrawLibrarySection()
        {
            EditorGUILayout.LabelField("Model Library", EditorStyles.boldLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _libraryFolder = EditorGUILayout.TextField("Folder", _libraryFolder);
                if (EditorGUI.EndChangeCheck())
                {
                    EditorPrefs.SetString(LibraryFolderKey, _libraryFolder);
                    RefreshLibrary();
                }

                if (GUILayout.Button("Browse", GUILayout.Width(60f)))
                {
                    BrowseForFolder();
                }

                if (GUILayout.Button("Refresh", GUILayout.Width(60f)))
                {
                    RefreshLibrary();
                }
            }

            if (_library.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    string.Format("No rigged models found in '{0}'. Point the folder at your character models, or drag one into the Model field below.", _libraryFolder),
                    MessageType.Info);
            }
            else
            {
                DrawLibraryGrid();
            }

            EditorGUI.BeginChangeCheck();
            _model = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Model", "The model to swap in. Accepts an imported model asset or another character in the scene."),
                _model, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                _plan = null;
            }

            _swapOnSelect = EditorGUILayout.ToggleLeft(
                new GUIContent("Swap immediately when a model is picked", "Applies the swap as soon as you click a model so you can preview it in the Scene view."),
                _swapOnSelect);
        }

        private void DrawLibraryGrid()
        {
            if (_tileStyle == null)
            {
                _tileStyle = new GUIStyle(GUI.skin.button)
                {
                    imagePosition = ImagePosition.ImageAbove,
                    fixedHeight = 92f,
                    wordWrap = true,
                    fontSize = 10
                };
            }

            GUIContent[] tiles = _library.Select(BuildTile).ToArray();
            int columns = Mathf.Max(1, Mathf.FloorToInt((position.width - 30f) / 88f));
            int selected = _library.IndexOf(_model);

            EditorGUI.BeginChangeCheck();
            selected = GUILayout.SelectionGrid(selected, tiles, columns, _tileStyle);
            if (EditorGUI.EndChangeCheck() && selected >= 0 && selected < _library.Count)
            {
                _model = _library[selected];
                _plan = null;

                if (_swapOnSelect)
                {
                    ApplySwap();
                }
            }
        }

        private GUIContent BuildTile(GameObject model)
        {
            Texture2D preview = AssetPreview.GetAssetPreview(model) ?? AssetPreview.GetMiniThumbnail(model);
            return new GUIContent(model.name, preview, AssetDatabase.GetAssetPath(model));
        }

        private void DrawOptionsSection()
        {
            _showOptions = EditorGUILayout.Foldout(_showOptions, "Options", true, EditorStyles.foldoutHeader);
            if (!_showOptions)
            {
                return;
            }

            EditorGUI.BeginChangeCheck();
            using (new EditorGUI.IndentLevelScope())
            {
                _options.Materials = (MaterialMode)EditorGUILayout.EnumPopup(
                    new GUIContent("Materials", "Take materials from the incoming model, or keep the ones already on the character."),
                    _options.Materials);

                _options.RigFit = (RigFitMode)EditorGUILayout.EnumPopup(
                    new GUIContent("Rig fit", "How to reconcile a model whose skeleton has the same bone names but a different rest pose. Auto picks per model."),
                    _options.RigFit);

                if (_options.RigFit != RigFitMode.Direct)
                {
                    _options.GeneratedMeshFolder = EditorGUILayout.TextField(
                        new GUIContent("Rebaked mesh folder", "Where the refitted mesh assets are written."),
                        _options.GeneratedMeshFolder);
                }

                _options.GraftMissingBones = EditorGUILayout.Toggle(
                    new GUIContent("Graft missing bones", "Adds any bone the incoming model needs that the character's skeleton does not have."),
                    _options.GraftMissingBones);

                _options.RemoveUnusedRenderers = EditorGUILayout.Toggle(
                    new GUIContent("Remove unused renderers", "Deletes mesh parts the incoming model does not use."),
                    _options.RemoveUnusedRenderers);

                _options.SwapAttachedProps = EditorGUILayout.Toggle(
                    new GUIContent("Handle attached props", "Detects accessories parented straight to a bone, such as hats, hair, bags and belts, so you can pick which ones to add."),
                    _options.SwapAttachedProps);

                if (_options.SwapAttachedProps)
                {
                    _options.RemoveUnselectedProps = EditorGUILayout.Toggle(
                        new GUIContent("Remove unselected props", "Takes accessories off the character again once they are unticked."),
                        _options.RemoveUnselectedProps);
                }

                _options.CopyBlendShapeWeights = EditorGUILayout.Toggle(
                    new GUIContent("Keep blend shape weights", "Re-applies blend shape weights by name after the mesh is replaced."),
                    _options.CopyBlendShapeWeights);

                _options.IgnoreBoneNamespace = EditorGUILayout.Toggle(
                    new GUIContent("Ignore bone namespace", "Matches 'mixamorig:Hips' to 'Hips' when exporters disagree on the bone prefix."),
                    _options.IgnoreBoneNamespace);
            }

            if (EditorGUI.EndChangeCheck())
            {
                _plan = null;
            }
        }

        /// <summary>
        /// The props the chosen model offers, each with its own tick box. Nothing is attached unless it is
        /// ticked here, so a model never drags its whole wardrobe onto the character.
        /// </summary>
        private void DrawPropsSection()
        {
            if (!_options.SwapAttachedProps)
            {
                return;
            }

            _showProps = EditorGUILayout.Foldout(_showProps, "Props & Accessories", true, EditorStyles.foldoutHeader);
            if (!_showProps)
            {
                return;
            }

            EditorGUI.BeginChangeCheck();
            _propLibrary = (CharacterPropLibrary)EditorGUILayout.ObjectField(
                new GUIContent("Reusable prop library", "Props extracted from the reference character; available regardless of which character model is selected."),
                _propLibrary,
                typeof(CharacterPropLibrary),
                false);
            if (EditorGUI.EndChangeCheck())
            {
                _plan = null;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox(
                    _propLibrary != null
                        ? string.Format("{0} reusable prop(s) loaded.", _propLibrary.Props != null ? _propLibrary.Props.Count : 0)
                        : "No extracted prop library is assigned.",
                    _propLibrary != null ? MessageType.Info : MessageType.Warning);

                GameObject extractFrom = CharacterCustomisationPotionRushAutoSkinner.ModelAssetOf(_target);
                if (extractFrom == null && _propLibrary != null && _propLibrary.BaseCharacter != null)
                {
                    extractFrom = _propLibrary.BaseCharacter;
                }
                using (new EditorGUI.DisabledScope(extractFrom == null))
                {
                    if (GUILayout.Button(
                            new GUIContent("Extract from character", extractFrom != null
                                ? string.Format("Adds the props and optional clothing modelled into '{0}' to the library.", extractFrom.name)
                                : "Pick a target character made from a model or prefab first."),
                            GUILayout.Width(160f), GUILayout.Height(36f)))
                    {
                        _propLibrary = CharacterCustomisationPotionRushPropExtractor.Extract(AssetDatabase.GetAssetPath(extractFrom));
                        _plan = null;
                    }
                }
            }

            DrawClothingImport();
            DrawPropImport();
            DrawAutoSkinImport();
            DrawAdjustment();

            CharacterSwapPlan plan = CurrentPlan();
            if (plan.Props.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    _model == null
                        ? "Pick a model to see the props it offers."
                        : string.Format(
                            "Neither '{0}' nor the character has any props or clothing. Add a garment with the field above.",
                            _model.name),
                    MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(
                    string.Format("{0} of {1} selected", plan.Props.Count(p => p.Selected), plan.Props.Count),
                    EditorStyles.miniLabel);

                if (GUILayout.Button("All", EditorStyles.miniButtonLeft, GUILayout.Width(44f)))
                {
                    SelectAllProps(plan, true);
                }

                if (GUILayout.Button("None", EditorStyles.miniButtonRight, GUILayout.Width(44f)))
                {
                    SelectAllProps(plan, false);
                }
            }

            using (new EditorGUI.IndentLevelScope())
            {
                foreach (PropSwapPlan prop in plan.Props)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUI.BeginChangeCheck();
                        bool selected = EditorGUILayout.ToggleLeft(
                            new GUIContent(DescribeProp(prop), DescribePropTooltip(prop)),
                            prop.Selected);
                        if (EditorGUI.EndChangeCheck())
                        {
                            _options.SetPropSelected(prop.Name, selected);
                            _plan = null;
                        }

                        EditorGUILayout.LabelField(
                            prop.AttachBoneMissing
                                ? string.Format("{0} (missing)", prop.AttachBoneName)
                                : prop.AttachBoneName,
                            EditorStyles.miniLabel,
                            GUILayout.Width(140f));

                        DrawAdjustButton(prop.Name);
                    }
                }
            }
        }

        /// <summary>
        /// Adds clothing, such as a robe, to the library. Its skinned mesh, materials and bone names are
        /// recorded so it can be bound to whichever character skeleton is being customised.
        /// </summary>
        private void DrawClothingImport()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                _clothingModel = (GameObject)EditorGUILayout.ObjectField(
                    new GUIContent("Add clothing", "A model or prefab holding the garment's Skinned Mesh Renderer, for example a robe."),
                    _clothingModel, typeof(GameObject), true);

                using (new EditorGUI.DisabledScope(_clothingModel == null))
                {
                    if (GUILayout.Button("Add", GUILayout.Width(60f)))
                    {
                        _propLibrary = CharacterCustomisationPotionRushPropExtractor.AddSkinnedGarments(
                            _propLibrary, _clothingModel);
                        _plan = null;
                    }
                }
            }
        }

        /// <summary>
        /// Picks a rigid accessory that no model carries, such as a ball or a staff, and the bone it goes on.
        /// Nothing changes until Apply Swap, which makes the object a child of that bone.
        /// </summary>
        private void DrawPropImport()
        {
            EditorGUI.BeginChangeCheck();
            _newProp = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Add prop", "A scene object, prefab or model with Mesh Renderers, for example a ball. Choose the bone it goes on, then click Apply Swap to make it a child of that bone."),
                _newProp, typeof(GameObject), true);
            if (EditorGUI.EndChangeCheck())
            {
                _propStatus = null;
                SuggestBone();
            }

            if (_newProp == null)
            {
                if (!string.IsNullOrEmpty(_propStatus))
                {
                    EditorGUILayout.HelpBox(_propStatus, MessageType.Info);
                }

                return;
            }

            using (new EditorGUI.IndentLevelScope())
            {
                List<string> bones = TargetBoneNames();
                if (bones.Count == 0)
                {
                    EditorGUILayout.HelpBox("Pick a target character to choose the bone this prop goes on.", MessageType.Warning);
                    return;
                }

                int index = Mathf.Max(0, bones.IndexOf(_newPropBone));
                index = EditorGUILayout.Popup(
                    new GUIContent("Attach to bone", "The bone the prop becomes a child of and follows during animation."),
                    index, bones.ToArray());
                _newPropBone = bones[index];

                EditorGUILayout.HelpBox(
                    string.Format(
                        EditorUtility.IsPersistent(_newProp)
                            ? "Click Apply Swap to put '{0}' on {1}."
                            : "Click Apply Swap to make '{0}' a child of {1}. It keeps the place you gave it in the Scene view.",
                        _newProp.name, _newPropBone),
                    MessageType.Info);
            }
        }

        /// <summary>
        /// Turns a static (unrigged) mesh into a skinned prop: weights are copied from the base character's
        /// body so it bends with the skeleton like any other garment. The prop is either modelled in the base
        /// character's space already, or placed by hand on a stand-in of the base character first.
        /// </summary>
        private void DrawAutoSkinImport()
        {
            EditorGUILayout.Space(2f);

            EditorGUI.BeginChangeCheck();
            _autoSkinSource = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Auto-skin mesh", string.Format(
                    "A static mesh FBX with no rig, for example a hat, cape or sword. It is skinned to the base character's skeleton. " +
                    "FBX files dropped into '{0}' are skinned automatically.",
                    CharacterCustomisationPotionRushAutoSkinner.DropFolderPath)),
                _autoSkinSource, typeof(GameObject), false);
            if (EditorGUI.EndChangeCheck())
            {
                EndPlacement();
                _autoSkinStatus = null;
                _autoSkinSettings = CharacterCustomisationPotionRushAutoSkinner.LoadSettings(_autoSkinSource);
                _autoSkinBase = CharacterCustomisationPotionRushAutoSkinner.ResolveBaseCharacter(_autoSkinSettings, _propLibrary) ?? _autoSkinBase;
            }

            if (_autoSkinSource == null)
            {
                DrawAutoSkinStatus();
                DrawRebakeAllButton();
                return;
            }

            using (new EditorGUI.IndentLevelScope())
            {
                DrawAutoSkinBase();

                _autoSkinSettings.Mode = (AutoSkinMode)EditorGUILayout.EnumPopup(
                    new GUIContent("Mode",
                        "Smooth: bends with the body like cloth (cape, robe, scarf).\n" +
                        "Rigid: the whole prop follows one bone (helmet, glasses, sword).\n" +
                        "Rigid Per Piece: each separate piece follows its own bone (belt with pouches, armour plates)."),
                    _autoSkinSettings.Mode);

                _showAutoSkinAdvanced = EditorGUILayout.Foldout(_showAutoSkinAdvanced, "Advanced", true);
                if (_showAutoSkinAdvanced)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        _autoSkinSettings.MaxInfluences = EditorGUILayout.IntSlider(
                            new GUIContent("Bones per vertex", "How many bones may move one vertex."),
                            _autoSkinSettings.MaxInfluences, 1, 4);
                        _autoSkinSettings.MaxDistance = EditorGUILayout.Slider(
                            new GUIContent("Max distance", "How far from the skin, as a fraction of the body's height, a vertex may be and still copy its weights directly. Vertices further out are weighted from their neighbours."),
                            _autoSkinSettings.MaxDistance, 0.01f, 0.5f);
                        _autoSkinSettings.MaxNormalAngle = EditorGUILayout.Slider(
                            new GUIContent("Max normal angle", "A vertex facing away from the skin beneath it by more than this is weighted from its neighbours. Stops a robe between the legs following the wrong leg."),
                            _autoSkinSettings.MaxNormalAngle, 0f, 180f);
                        using (new EditorGUI.DisabledScope(_autoSkinSettings.Mode != AutoSkinMode.Smooth))
                        {
                            _autoSkinSettings.SmoothIterations = EditorGUILayout.IntSlider(
                                new GUIContent("Smoothing", "Smoothing passes over the copied weights, for softer bends."),
                                _autoSkinSettings.SmoothIterations, 0, 20);
                        }

                        _autoSkinSettings.MinLimbShare = EditorGUILayout.Slider(
                            new GUIContent("Ignore minor limbs", "A limb giving less than this share of the prop's weights, and touching it from one side only (a hand beside a skirt), is ignored. Limbs the prop goes around, like legs inside a robe, are always kept. 0 keeps every limb."),
                            _autoSkinSettings.MinLimbShare, 0f, 0.5f);

                        _autoSkinSettings.IgnoredBones = EditorGUILayout.TextField(
                            new GUIContent("Ignore bones", "Comma-separated bones that must not move the prop, each with every bone below it. For a cape, 'Elbow_L, Elbow_R, Head_M' stops the hands inside it and the head from dragging the cloth."),
                            _autoSkinSettings.IgnoredBones ?? string.Empty);

                        _autoSkinSettings.IgnoreDigitBones = EditorGUILayout.Toggle(
                            new GUIContent("Ignore finger & toe bones", "Gives finger and toe weights to the hand or foot. Turn off for gloves."),
                            _autoSkinSettings.IgnoreDigitBones);
                    }
                }

                bool placing = _placementGhost != null && _placementProp != null;
                if (placing)
                {
                    EditorGUILayout.HelpBox(
                        "Move, rotate and scale the prop on the stand-in character in the Scene view, then click Bake & Add.",
                        MessageType.Info);
                }
                else
                {
                    bool placed = _autoSkinSettings.Position != Vector3.zero ||
                                  _autoSkinSettings.Rotation != Quaternion.identity ||
                                  _autoSkinSettings.Scale != Vector3.one;
                    EditorGUILayout.LabelField(
                        new GUIContent("Placement", "Where the prop sits on the base character. 'As modelled' means the FBX was exported in the base character's own space."),
                        new GUIContent(placed ? "Placed by hand" : "As modelled"),
                        EditorStyles.miniLabel);
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(EditorGUI.indentLevel * 15f);
                    if (placing)
                    {
                        if (GUILayout.Button("Cancel Placement"))
                        {
                            EndPlacement();
                        }
                    }
                    else
                    {
                        if (GUILayout.Button(new GUIContent("Place in Scene", "Shows the prop on a stand-in of the base character so you can position it by hand.")))
                        {
                            BeginPlacement();
                        }

                        if (GUILayout.Button(new GUIContent("Reset Placement", "Go back to the position the FBX was modelled in."), GUILayout.Width(110f)))
                        {
                            _autoSkinSettings.Position = Vector3.zero;
                            _autoSkinSettings.Rotation = Quaternion.identity;
                            _autoSkinSettings.Scale = Vector3.one;
                        }
                    }

                    using (new EditorGUI.DisabledScope(!CharacterCustomisationPotionRushAutoSkinner.IsRigged(_autoSkinBase)))
                    {
                        if (GUILayout.Button(new GUIContent("Bake & Add", "Skin the mesh to the chosen character's skeleton, add it to the prop library and put it on the target character."), GUILayout.Width(90f)))
                        {
                            BakeAutoSkinProp();
                        }
                    }
                }
            }

            DrawAutoSkinStatus();
            DrawRebakeAllButton();
        }

        /// <summary>
        /// The rigged character the mesh is skinned to: its weights are copied from that character's body, so
        /// the prop fits it best. Any model or prefab with Skinned Mesh Renderers will do.
        /// </summary>
        private void DrawAutoSkinBase()
        {
            if (_autoSkinBase == null)
            {
                _autoSkinBase = _propLibrary != null && _propLibrary.BaseCharacter != null
                    ? _propLibrary.BaseCharacter
                    : CharacterCustomisationPotionRushAutoSkinner.ModelAssetOf(_target);
            }

            GameObject targetModel = CharacterCustomisationPotionRushAutoSkinner.ModelAssetOf(_target);
            using (new EditorGUILayout.HorizontalScope())
            {
                _autoSkinBase = (GameObject)EditorGUILayout.ObjectField(
                    new GUIContent("Skin to character",
                        "The rigged character (model or prefab) whose body the weights are copied from. The prop fits this character best; " +
                        "other characters wear it by bone name. Meshes dropped into the auto-skin folder use the character chosen here last."),
                    _autoSkinBase, typeof(GameObject), false);

                using (new EditorGUI.DisabledScope(targetModel == null || targetModel == _autoSkinBase))
                {
                    if (GUILayout.Button(new GUIContent("Use Target", "Skin to the model the target character was made from."), GUILayout.Width(80f)))
                    {
                        _autoSkinBase = targetModel;
                        EndPlacement();
                    }
                }
            }

            if (_autoSkinBase == null)
            {
                WrappedHelpBox("Pick the rigged character to skin the mesh to.", MessageType.Warning);
            }
            else if (!CharacterCustomisationPotionRushAutoSkinner.IsRigged(_autoSkinBase))
            {
                WrappedHelpBox(string.Format("'{0}' has no skinned meshes with bones, so there is nothing to copy weights from.", _autoSkinBase.name), MessageType.Warning);
            }
            else if (targetModel != null && targetModel != _autoSkinBase)
            {
                WrappedHelpBox(string.Format(
                    "The target '{0}' is a different character. It will wear the prop by bone name, so it may not fit. Click 'Use Target' to skin it to the target instead.",
                    _target.name), MessageType.Info);
            }
        }

        /// <summary>
        /// "Adjust" next to an auto-skinned prop the character wears: move, rotate or scale it by hand on the
        /// character, then re-skin it there.
        /// </summary>
        private void DrawAdjustButton(string propName)
        {
            CharacterPropLibraryEntry entry = _propLibrary != null && _propLibrary.Props != null
                ? _propLibrary.Props.FirstOrDefault(p => p != null && p.Name == propName)
                : null;
            if (!CharacterCustomisationPotionRushAutoSkinner.IsAutoSkinned(entry))
            {
                GUILayout.Space(56f);
                return;
            }

            bool worn = _target != null && _target.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r => r.name == propName);
            string tooltip = !worn
                ? "Apply Swap first: the character does not wear this prop yet."
                : entry.SourceAsset == null
                    ? "Its source mesh is no longer in the project, so it cannot be re-skinned."
                    : "Move, rotate or scale this prop on the character by typed amounts, then re-skin it in its new place.";
            using (new EditorGUI.DisabledScope(Adjusting || !worn || entry.SourceAsset == null || EditorApplication.isPlaying))
            {
                if (GUILayout.Button(new GUIContent("Adjust", tooltip), EditorStyles.miniButton, GUILayout.Width(52f)))
                {
                    EndPlacement();
                    string message;
                    _adjuster = CharacterCustomisationPotionRushPropAdjuster.Begin(_target, entry, out message);
                    _adjustStatus = message;
                    _adjustStatusType = MessageType.Warning;
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawAdjustment()
        {
            if (!Adjusting)
            {
                if (!string.IsNullOrEmpty(_adjustStatus))
                {
                    WrappedHelpBox(_adjustStatus, _adjustStatusType);
                }

                return;
            }

            EditorGUILayout.LabelField(string.Format("Adjust '{0}'", _adjuster.PropName), EditorStyles.boldLabel);
            WrappedHelpBox(
                "Amounts are from where the prop is now, in the character's own directions: +Y up, +Z forward, " +
                "+X the character's right. Rotate and Scale turn around the prop's centre. The Scene view shows the result. " +
                "Apply re-skins the prop there and keeps the place for re-bakes; Cancel leaves it as it was.",
                MessageType.Info);

            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUI.BeginChangeCheck();
                _adjuster.Move = EditorGUILayout.Vector3Field(
                    new GUIContent("Move", "Distance to move, in the character's own units (before any scale on its root)."), _adjuster.Move);
                _adjuster.Rotate = EditorGUILayout.Vector3Field(
                    new GUIContent("Rotate", "Degrees to turn around the X (tip forward/back), Y (turn left/right) and Z (tilt sideways) axes."), _adjuster.Rotate);
                _adjuster.Scale = EditorGUILayout.Vector3Field(
                    new GUIContent("Scale", "Size multiplier per axis. 1 keeps the size."), _adjuster.Scale);

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.PrefixLabel(new GUIContent("Uniform scale", "Sets all three Scale values at once."));
                    float uniform = EditorGUILayout.Slider(_adjuster.Scale.x, 0.25f, 3f);
                    if (!Mathf.Approximately(uniform, _adjuster.Scale.x))
                    {
                        _adjuster.Scale = Vector3.one * uniform;
                    }
                }

                if (EditorGUI.EndChangeCheck() && _adjuster.Refresh())
                {
                    SceneView.RepaintAll();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Reset", "Back to no change.")))
                {
                    GUI.FocusControl(null);
                    _adjuster.ResetValues();
                    SceneView.RepaintAll();
                }

                if (GUILayout.Button(new GUIContent("Apply", "Re-skin the prop in its new place and keep that place.")))
                {
                    string report = _adjuster.Apply(ref _propLibrary, _options);
                    _adjuster = null;
                    _adjustStatus = report;
                    _adjustStatusType = MessageType.Info;
                    _plan = null;
                    if (_autoSkinSource != null)
                    {
                        _autoSkinSettings = CharacterCustomisationPotionRushAutoSkinner.LoadSettings(_autoSkinSource);
                    }

                    SceneView.RepaintAll();
                    GUIUtility.ExitGUI();
                }

                if (GUILayout.Button(new GUIContent("Cancel", "Leave the prop where it was.")))
                {
                    EndAdjustment();
                    _adjustStatus = null;
                    GUIUtility.ExitGUI();
                }
            }
        }

        /// <summary>A help box whose text wraps to the window instead of widening it.</summary>
        private void WrappedHelpBox(string text, MessageType type)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.MaxWidth(position.width - 24f)))
            {
                EditorGUILayout.HelpBox(text, type);
            }
        }

        private void DrawAutoSkinStatus()
        {
            if (!string.IsNullOrEmpty(_autoSkinStatus))
            {
                EditorGUILayout.HelpBox(_autoSkinStatus, _autoSkinStatusType);
            }
        }

        private void DrawRebakeAllButton()
        {
            if (_propLibrary == null || !_propLibrary.Props.Any(CharacterCustomisationPotionRushAutoSkinner.IsAutoSkinned))
            {
                return;
            }

            if (GUILayout.Button(new GUIContent("Re-bake All Auto-skinned Props", "Bakes every auto-skinned prop again from its FBX and saved settings.")))
            {
                string report;
                _propLibrary = CharacterCustomisationPotionRushAutoSkinner.RebakeAll(_propLibrary, out report);
                _autoSkinStatus = report;
                _autoSkinStatusType = MessageType.Info;
                _plan = null;
            }
        }

        /// <summary>
        /// Spawns an unsaved stand-in of the base character with the prop on it, in the pose the weights are
        /// copied in, so the artist can drag the prop into place.
        /// </summary>
        private void BeginPlacement()
        {
            EndPlacement();

            GameObject baseCharacter = _autoSkinBase;
            if (baseCharacter == null || _autoSkinSource == null)
            {
                return;
            }

            _placementGhost = (GameObject)Instantiate(baseCharacter);
            _placementGhost.name = "Auto-skin placement (not saved)";
            _placementGhost.transform.position = _target != null
                ? _target.transform.position + Vector3.right * 1.5f
                : Vector3.zero;

            _placementProp = (GameObject)Instantiate(_autoSkinSource, _placementGhost.transform);
            _placementProp.name = _autoSkinSource.name;
            _placementProp.transform.localPosition = _autoSkinSettings.Position;
            _placementProp.transform.localRotation = _autoSkinSettings.Rotation;
            _placementProp.transform.localScale = _autoSkinSettings.Scale;

            foreach (Transform t in _placementGhost.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.hideFlags = HideFlags.DontSave;
            }

            Selection.activeGameObject = _placementProp;
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.FrameSelected();
            }
        }

        private void EndPlacement()
        {
            if (_placementGhost != null)
            {
                DestroyImmediate(_placementGhost);
            }

            _placementGhost = null;
            _placementProp = null;
        }

        private void BakeAutoSkinProp()
        {
            if (_autoSkinSource == null)
            {
                return;
            }

            if (_placementGhost != null && _placementProp != null)
            {
                Matrix4x4 offset = _placementGhost.transform.worldToLocalMatrix * _placementProp.transform.localToWorldMatrix;
                _autoSkinSettings.Position = offset.GetColumn(3);
                _autoSkinSettings.Rotation = offset.rotation;
                _autoSkinSettings.Scale = offset.lossyScale;
                EndPlacement();
            }

            _autoSkinSettings.BaseCharacterGuid = CharacterCustomisationPotionRushAutoSkinner.GuidOf(_autoSkinBase);
            _autoSkinSettings.Sanitise();
            CharacterCustomisationPotionRushAutoSkinner.SaveSettings(_autoSkinSource, _autoSkinSettings);

            string report;
            CharacterPropLibraryEntry entry = CharacterCustomisationPotionRushAutoSkinner.Bake(
                ref _propLibrary, _autoSkinSource, _autoSkinSettings, out report);
            _plan = null;

            // The character chosen last is the one meshes dropped into the auto-skin folder are skinned to.
            if (entry != null && _propLibrary != null && _propLibrary.BaseCharacter != _autoSkinBase)
            {
                Undo.RecordObject(_propLibrary, "Set auto-skin character");
                _propLibrary.BaseCharacter = _autoSkinBase;
                EditorUtility.SetDirty(_propLibrary);
                AssetDatabase.SaveAssets();
            }

            if (entry == null)
            {
                _autoSkinStatus = report;
                _autoSkinStatusType = MessageType.Warning;
                return;
            }

            _options.SetPropSelected(entry.Name, true);
            if (_target != null)
            {
                GameObject worn = CharacterCustomisationPotionRushSwapper.AttachLibrarySkinnedProp(_target, entry, _options);
                if (worn != null)
                {
                    EditorSceneManager.MarkSceneDirty(_target.scene);
                    report += string.Format("\nNow worn by '{0}'.", _target.name);
                }
            }

            _autoSkinStatus = report;
            _autoSkinStatusType = MessageType.Info;
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Puts the prop picked in "Add prop" on its bone. A scene object becomes a child of the bone where it
        /// stands; a prefab or model is placed at the bone. Either way it is recorded in the library and ticked,
        /// so later swaps keep it. Returns whether a prop was attached.
        /// </summary>
        private bool AttachPendingProp()
        {
            if (_newProp == null || _target == null)
            {
                return false;
            }

            HashSet<Transform> bones = TargetBones();
            Transform bone = bones.FirstOrDefault(b => b.name == _newPropBone);
            if (bone == null)
            {
                _propStatus = string.Format("'{0}' has no bone called '{1}'.", _target.name, _newPropBone);
                return false;
            }

            string propName = _newProp.name;
            bool inScene = !EditorUtility.IsPersistent(_newProp);

            // Adding a prop again replaces the one of the same name the character already wears.
            foreach (Transform worn in _target.GetComponentsInChildren<Transform>(true)
                         .Where(t => t.name == propName && t.gameObject != _newProp && t.parent != null && bones.Contains(t.parent))
                         .ToList())
            {
                Undo.DestroyObjectImmediate(worn.gameObject);
            }
            if (inScene && _newProp.transform.parent != bone)
            {
                Undo.SetTransformParent(_newProp.transform, bone, "Attach character prop");
            }

            Transform placement = _newProp.transform;
            CharacterPropLibrary library = CharacterCustomisationPotionRushPropExtractor.AddRigidProp(
                _propLibrary, _newProp, bone.name,
                inScene ? placement.localPosition : Vector3.zero,
                inScene ? placement.localRotation : Quaternion.identity,
                placement.localScale);
            CharacterPropLibraryEntry entry = library != null
                ? library.Props.FirstOrDefault(p => p != null && p.Name == propName && !p.IsSkinnedMesh)
                : null;
            if (entry == null)
            {
                return false;
            }

            _propLibrary = library;
            _options.SetPropSelected(propName, true);
            if (!inScene)
            {
                CharacterCustomisationPotionRushSwapper.AttachLibraryProp(_target, entry, _options);
            }

            EditorSceneManager.MarkSceneDirty(_target.scene);
            _propStatus = string.Format("'{0}' is now a child of {1} on '{2}'.", propName, bone.name, _target.name);
            _newProp = null;
            _plan = null;
            return true;
        }

        /// <summary>
        /// Starts the bone choice on the bone nearest to where a scene object stands, or on its own bone when it
        /// is already parented to one. The choice can still be changed before Apply Swap.
        /// </summary>
        private void SuggestBone()
        {
            if (_newProp == null || EditorUtility.IsPersistent(_newProp) || _target == null)
            {
                return;
            }

            HashSet<Transform> bones = TargetBones();
            Transform parent = _newProp.transform.parent;
            Transform suggested = parent != null && bones.Contains(parent) ? parent : NearestBone(_newProp, bones);
            if (suggested != null)
            {
                _newPropBone = suggested.name;
            }
        }

        /// <summary>
        /// The bone closest to the object, or null when the object is not on the character at all. Finger, toe
        /// and end bones give way to the hand or foot they belong to, so a held prop does not wobble with a
        /// curling finger.
        /// </summary>
        private Transform NearestBone(GameObject prop, HashSet<Transform> bones)
        {
            Renderer[] propRenderers = prop.GetComponentsInChildren<Renderer>(true);
            SkinnedMeshRenderer[] body = _target.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (propRenderers.Length == 0 || body.Length == 0 || bones.Count == 0)
            {
                return null;
            }

            Bounds propBounds = propRenderers[0].bounds;
            foreach (Renderer renderer in propRenderers)
            {
                propBounds.Encapsulate(renderer.bounds);
            }

            Bounds bodyBounds = body[0].bounds;
            foreach (SkinnedMeshRenderer renderer in body)
            {
                bodyBounds.Encapsulate(renderer.bounds);
            }

            Vector3 centre = propBounds.center;
            if (!bodyBounds.Intersects(propBounds))
            {
                return null;
            }

            Transform nearest = bones.OrderBy(bone => Vector3.Distance(bone.position, centre)).First();
            while (IsDigitBone(nearest.name) && nearest.parent != null && bones.Contains(nearest.parent))
            {
                nearest = nearest.parent;
            }

            return nearest;
        }

        private static bool IsDigitBone(string boneName)
        {
            string name = boneName.ToLowerInvariant();
            return new[] { "finger", "thumb", "index", "middle", "ring", "pinky", "toe", "end" }
                .Any(token => name.Contains(token));
        }

        private HashSet<Transform> TargetBones()
        {
            if (_target == null)
            {
                return new HashSet<Transform>();
            }

            var renderers = _target.GetComponentsInChildren<SkinnedMeshRenderer>(true).ToList();
            var bones = new HashSet<Transform>(renderers.SelectMany(r => r.bones ?? new Transform[0]).Where(b => b != null));
            foreach (SkinnedMeshRenderer renderer in renderers.Where(r => r.rootBone != null))
            {
                bones.Add(renderer.rootBone);
            }

            return bones;
        }

        private List<string> TargetBoneNames()
        {
            return TargetBones().Select(b => b.name).Distinct().OrderBy(n => n).ToList();
        }

        private static string DescribeProp(PropSwapPlan prop)
        {
            string kind = CharacterCustomisationPotionRushAutoSkinner.IsAutoSkinned(prop.LibraryEntry)
                ? "  (auto-skinned)"
                : prop.IsSkinned ? "  (clothing)" : string.Empty;
            return prop.Inherited
                ? string.Format("{0}{1}  (kept)", prop.Name, kind)
                : string.Format("{0}{1}", prop.Name, kind);
        }

        private static string DescribePropTooltip(PropSwapPlan prop)
        {
            if (prop.IsSkinned)
            {
                return string.Format(
                    "Skinned to the character's bones from '{0}', so it deforms with the animation.",
                    prop.AttachBoneName);
            }

            return prop.Inherited
                ? string.Format("Already on the character. Attaches to '{0}'.", prop.AttachBoneName)
                : string.Format("Attaches to '{0}'.", prop.AttachBoneName);
        }

        private void SelectAllProps(CharacterSwapPlan plan, bool selected)
        {
            foreach (PropSwapPlan prop in plan.Props)
            {
                _options.SetPropSelected(prop.Name, selected);
            }

            _plan = null;
        }

        private void DrawReportSection()
        {
            EditorGUILayout.LabelField("Compatibility", EditorStyles.boldLabel);

            CharacterSwapPlan plan = CurrentPlan();

            foreach (string error in plan.Errors)
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }

            if (plan.Meshes.Count == 0)
            {
                return;
            }

            DrawRigFitAdvice(plan);

            foreach (string warning in plan.Warnings)
            {
                EditorGUILayout.HelpBox(warning, MessageType.Warning);
            }

            foreach (MeshSwapPlan mesh in plan.Meshes)
            {
                string status = mesh.MissingBones.Count == 0
                    ? string.Format("{0}/{1} bones matched", mesh.MatchedBones, mesh.BoneCount)
                    : string.Format("{0}/{1} bones matched, {2} to graft: {3}",
                        mesh.MatchedBones, mesh.BoneCount, mesh.MissingBones.Count,
                        string.Join(", ", mesh.MissingBones.ToArray()));

                EditorGUILayout.LabelField(
                    new GUIContent(string.Format("{0}{1}", mesh.Name, mesh.IsNew ? "  (new)" : string.Empty)),
                    new GUIContent(status),
                    EditorStyles.miniLabel);
            }

            foreach (PropSwapPlan prop in plan.Props.Where(p => p.Selected))
            {
                EditorGUILayout.LabelField(
                    new GUIContent(string.Format("{0}  ({1})", prop.Name, prop.IsSkinned ? "clothing" : "prop")),
                    new GUIContent(string.Format("attaches to {0}", prop.AttachBoneMissing
                        ? string.Format("{0} (missing)", prop.AttachBoneName)
                        : prop.AttachBoneName)),
                    EditorStyles.miniLabel);
            }
        }

        private void DrawRigFitAdvice(CharacterSwapPlan plan)
        {
            if (plan.RestPoseMatches)
            {
                EditorGUILayout.HelpBox(plan.FitAdvice, MessageType.None);
                return;
            }

            string summary = string.Format(
                "{0} of {1} shared bones differ in rest position (up to {2:F3} units). ",
                plan.MismatchedBoneCount, plan.SharedBoneCount, plan.MaxRestPoseDelta);

            bool followsAdvice = plan.EffectiveFit == plan.RecommendedFit;
            string applying = string.Format(" Applying '{0}'.", ObjectNames.NicifyVariableName(plan.EffectiveFit.ToString()));

            EditorGUILayout.HelpBox(summary + plan.FitAdvice + applying,
                followsAdvice ? MessageType.Info : MessageType.Warning);

            if (followsAdvice)
            {
                return;
            }

            if (GUILayout.Button(string.Format("Set rig fit to '{0}'", ObjectNames.NicifyVariableName(plan.RecommendedFit.ToString()))))
            {
                _options.RigFit = plan.RecommendedFit;
                _plan = null;
            }
        }

        private void DrawActionsSection()
        {
            CharacterSwapPlan plan = CurrentPlan();

            using (new EditorGUILayout.HorizontalScope())
            {
                bool propPending = _newProp != null && _target != null;
                using (new EditorGUI.DisabledScope(!plan.CanApply && !propPending))
                {
                    if (GUILayout.Button("Apply Swap", GUILayout.Height(28f)))
                    {
                        ApplySwap();
                    }
                }

                if (GUILayout.Button("Undo Last Swap", GUILayout.Height(28f), GUILayout.Width(120f)))
                {
                    Undo.PerformUndo();
                    _plan = null;
                }

                using (new EditorGUI.DisabledScope(_target == null))
                {
                    if (GUILayout.Button("Frame", GUILayout.Height(28f), GUILayout.Width(60f)))
                    {
                        FrameTarget();
                    }
                }
            }

            if (_lastResult != null)
            {
                EditorGUILayout.HelpBox(string.Join("\n", _lastResult.Messages.ToArray()), MessageType.Info);
            }
        }

        private CharacterSwapPlan CurrentPlan()
        {
            return _plan ?? (_plan = CharacterCustomisationPotionRushSwapper.BuildPlan(
                _target, _model, _options, _propLibrary));
        }

        private void ApplySwap()
        {
            // The prop picked in "Add prop" goes on first, so the swap sees it as worn and keeps it. With no
            // model picked, Apply Swap only attaches the prop.
            bool propAttached = AttachPendingProp();

            _plan = CharacterCustomisationPotionRushSwapper.BuildPlan(
                _target, _model, _options, _propLibrary);
            if (!_plan.CanApply)
            {
                if (propAttached)
                {
                    _plan = null;
                    SceneView.RepaintAll();
                }

                return;
            }

            _lastResult = CharacterCustomisationPotionRushSwapper.Apply(_plan, _options);
            _plan = null;

            EditorSceneManager.MarkSceneDirty(_target.scene);
            SceneView.RepaintAll();
        }

        private void FrameTarget()
        {
            Selection.activeGameObject = _target;
            if (SceneView.lastActiveSceneView != null)
            {
                SceneView.lastActiveSceneView.FrameSelected();
            }
        }

        private string DescribeCurrentModel(IEnumerable<SkinnedMeshRenderer> renderers)
        {
            List<string> sources = renderers
                .Where(r => r.sharedMesh != null)
                .Select(r => AssetDatabase.GetAssetPath(r.sharedMesh))
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct()
                .ToList();

            if (sources.Count == 0)
            {
                return "unknown";
            }

            return sources.Count == 1
                ? System.IO.Path.GetFileNameWithoutExtension(sources[0])
                : string.Format("mixed ({0} models)", sources.Count);
        }

        private void RefreshLibrary()
        {
            _library.Clear();

            if (string.IsNullOrEmpty(_libraryFolder) || !AssetDatabase.IsValidFolder(_libraryFolder))
            {
                return;
            }

            foreach (string guid in AssetDatabase.FindAssets("t:GameObject", new[] { _libraryFolder }))
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset != null && asset.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                {
                    _library.Add(asset);
                }
            }

            _library.Sort((a, b) => string.Compare(a.name, b.name, System.StringComparison.OrdinalIgnoreCase));
        }

        private void BrowseForFolder()
        {
            string absolute = EditorUtility.OpenFolderPanel("Model Library Folder", _libraryFolder, string.Empty);
            if (string.IsNullOrEmpty(absolute))
            {
                return;
            }

            if (!absolute.StartsWith(Application.dataPath))
            {
                EditorUtility.DisplayDialog("Character Customisation", "Pick a folder inside this project's Assets folder.", "OK");
                return;
            }

            _libraryFolder = "Assets" + absolute.Substring(Application.dataPath.Length);
            EditorPrefs.SetString(LibraryFolderKey, _libraryFolder);
            RefreshLibrary();
        }

        /// <summary>
        /// Walks up from a clicked bone or mesh part to the object that owns the skinned setup.
        /// Prefers the Animator host so leftover Mixamo armatures under Visual are ignored.
        /// </summary>
        private static GameObject FindCharacterIn(GameObject selected)
        {
            if (selected == null)
            {
                return null;
            }

            Transform current = selected.transform;
            GameObject fallback = null;
            while (current != null)
            {
                if (current.GetComponentInChildren<SkinnedMeshRenderer>(true) == null)
                {
                    current = current.parent;
                    continue;
                }

                fallback = current.gameObject;
                if (current.GetComponent<Animator>() != null)
                {
                    return current.gameObject;
                }

                current = current.parent;
            }

            if (fallback == null)
            {
                return null;
            }

            Animator animator = fallback.GetComponentInChildren<Animator>(true);
            if (animator != null && animator.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
            {
                return animator.gameObject;
            }

            return fallback;
        }
    }
}
