using System.Linq;
using Microsoft.MixedReality.Toolkit;
using Microsoft.MixedReality.Toolkit.Utilities.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Interactions;

/// <summary>
/// One-shot setup for HoloLens 2 (UWP + OpenXR + MRTK2).
/// Menu: HoloLens2 > Configure Project for HoloLens 2
/// Batch: Unity.exe -batchmode -quit -projectPath ... -executeMethod HoloLensProjectSetup.Run
/// </summary>
public static class HoloLensProjectSetup
{
    // App name = Unity product name = UWP package name (must differ between projects so both can be installed).
    const string AppName = "HoloShapes";
    const string ScenePath = "Assets/Scenes/HoloLens2Scene.unity";
    const string HoloLensFeatureSetId = "com.microsoft.openxr.featureset.hololens";

    [MenuItem("HoloLens2/Configure Project for HoloLens 2")]
    public static void Run()
    {
        // 1. UWP build target / settings
        EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.WSA, BuildTarget.WSAPlayer);
        EditorUserBuildSettings.wsaUWPBuildType = WSAUWPBuildType.D3D;
        EditorUserBuildSettings.wsaArchitecture = "ARM64"; // HoloLens 2 device. Use x64 for the emulator.
        EditorUserBuildSettings.wsaSubtarget = WSASubtarget.HoloLens;
        EditorUserBuildSettings.wsaBuildAndRunDeployTarget = WSABuildAndRunDeployTarget.DevicePortal;

        PlayerSettings.companyName = "Hololens2";
        PlayerSettings.productName = AppName;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.WSA, ScriptingImplementation.IL2CPP);
        PlayerSettings.WSA.packageName = AppName;
        foreach (var cap in new[]
                 {
                     PlayerSettings.WSACapability.SpatialPerception,
                     PlayerSettings.WSACapability.InternetClient,
                     PlayerSettings.WSACapability.InternetClientServer,
                     PlayerSettings.WSACapability.PrivateNetworkClientServer,
                     PlayerSettings.WSACapability.Microphone,
                     PlayerSettings.WSACapability.GazeInput,
                 })
        {
            PlayerSettings.WSA.SetCapability(cap, true);
        }

        // 2. XR Plug-in Management -> OpenXR loader for UWP
        if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget) || perTarget == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/XR")) AssetDatabase.CreateFolder("Assets", "XR");
            perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
        }
        if (!perTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.WSA))
            perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.WSA);

        var wsaSettings = perTarget.SettingsForBuildTarget(BuildTargetGroup.WSA);
        wsaSettings.InitManagerOnStart = true;
        bool loaderOk = XRPackageMetadataStore.AssignLoader(wsaSettings.Manager, typeof(OpenXRLoader).FullName, BuildTargetGroup.WSA);
        Debug.Log($"[HoloLensSetup] OpenXR loader assigned for UWP: {loaderOk}");
        EditorUtility.SetDirty(perTarget);

        // 3. OpenXR features: Microsoft HoloLens feature group + interaction profiles
        var featureSet = OpenXRFeatureSetManager.GetFeatureSetWithId(BuildTargetGroup.WSA, HoloLensFeatureSetId);
        if (featureSet != null)
        {
            featureSet.isEnabled = true;
            OpenXRFeatureSetManager.SetFeaturesFromEnabledFeatureSets(BuildTargetGroup.WSA);
        }
        else
        {
            Debug.LogWarning("[HoloLensSetup] Microsoft HoloLens feature set not found.");
        }

        var oxr = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.WSA);
        if (oxr != null)
        {
            foreach (var f in oxr.GetFeatures())
            {
                if (f is MicrosoftHandInteraction || f is EyeGazeInteraction)
                    f.enabled = true;
            }
            oxr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
            oxr.depthSubmissionMode = OpenXRSettings.DepthSubmissionMode.Depth16Bit;
            EditorUtility.SetDirty(oxr);
            Debug.Log("[HoloLensSetup] Enabled OpenXR features: " +
                      string.Join(", ", oxr.GetFeatures().Where(f => f.enabled).Select(f => f.name)));
        }

        // 4. TextMeshPro essentials (used by MRTK UI)
        if (!AssetDatabase.IsValidFolder("Assets/TextMesh Pro"))
            AssetDatabase.ImportPackage("Packages/com.unity.textmeshpro/Package Resources/TMP Essential Resources.unitypackage", false);

        // 5. Scene with MRTK + DefaultHoloLens2ConfigurationProfile
        if (!AssetDatabase.IsValidFolder("Assets/Scenes")) AssetDatabase.CreateFolder("Assets", "Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

        var profileGuid = AssetDatabase.FindAssets("DefaultHoloLens2ConfigurationProfile t:MixedRealityToolkitConfigurationProfile").FirstOrDefault();
        var profile = profileGuid == null ? null :
            AssetDatabase.LoadAssetAtPath<MixedRealityToolkitConfigurationProfile>(AssetDatabase.GUIDToAssetPath(profileGuid));
        Debug.Log($"[HoloLensSetup] MRTK profile: {(profile != null ? AssetDatabase.GetAssetPath(profile) : "NOT FOUND")}");
        MixedRealityInspectorUtility.AddMixedRealityToolkitToScene(profile);

        // Sample cube 1.5 m in front of the user, movable with hands (ObjectManipulator)
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = "SampleCube";
        cube.transform.position = new Vector3(0f, 0f, 1.5f);
        cube.transform.localScale = Vector3.one * 0.2f;
        var omType = System.Type.GetType("Microsoft.MixedReality.Toolkit.UI.ObjectManipulator, Microsoft.MixedReality.Toolkit.SDK");
        if (omType != null) cube.AddComponent(omType);
        var nearType = System.Type.GetType("Microsoft.MixedReality.Toolkit.Input.NearInteractionGrabbable, Microsoft.MixedReality.Toolkit");
        if (nearType != null) cube.AddComponent(nearType);

        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };

        AssetDatabase.SaveAssets();
        Debug.Log("[HoloLensSetup] DONE");
    }

    /// <summary>
    /// Adds the interaction/voice/debug components to the scene as serialized objects
    /// (more reliable than attaching them at runtime). Safe to run repeatedly.
    /// Batch: -executeMethod HoloLensProjectSetup.UpdateSceneComponents
    /// </summary>
    [MenuItem("HoloLens2/Update Scene Components (shapes + voice + debug panel)")]
    public static void UpdateSceneComponents()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);

        // The single SampleCube was replaced by ShapeManager, which spawns shapes at runtime.
        var oldCube = GameObject.Find("SampleCube");
        if (oldCube != null) Object.DestroyImmediate(oldCube);

        var managerGo = GameObject.Find("ShapeManager") ?? new GameObject("ShapeManager");
        AddIfMissing<ShapeManager>(managerGo);
        AddIfMissing<VoiceCommands>(managerGo);
        AddIfMissing<VoiceAssistant>(managerGo);
        managerGo.GetComponent<VoiceAssistant>().speechThreshold = 0.01f;
        var sm = managerGo.GetComponent<ShapeManager>();
        sm.shapeMaterial = GetOrCreateShapeMaterial();
        sm.outlineGazeMaterial = GetOrCreateUnlitMaterial("OutlineGaze", new Color(0.2f, 0.9f, 1f), UnityEngine.Rendering.CullMode.Front);
        sm.outlineSelectedMaterial = GetOrCreateUnlitMaterial("OutlineSelected", new Color(1f, 0.8f, 0.15f), UnityEngine.Rendering.CullMode.Front);
        AddIfMissing<SpawnFeedback>(managerGo);
        managerGo.GetComponent<SpawnFeedback>().particleMaterial =
            AssetDatabase.GetBuiltinExtraResource<Material>("Default-ParticleSystem.mat");
        GenerateIcons();
        var plateMat = GetOrCreateUnlitMaterial("PanelPlate", new Color(0.06f, 0.06f, 0.08f), UnityEngine.Rendering.CullMode.Back);

        // The PC voice server is plain HTTP on the local network.
        PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
        PlayerSettings.WSA.SetCapability(PlayerSettings.WSACapability.Microphone, true);
        PlayerSettings.WSA.SetCapability(PlayerSettings.WSACapability.PrivateNetworkClientServer, true);

        var panel = GameObject.Find("DebugPanel");
        if (panel == null)
        {
            panel = new GameObject("DebugPanel");
            panel.transform.position = new Vector3(0f, 0.22f, 1.2f);
            var tm = panel.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            tm.font = font;
            tm.fontSize = 48;
            tm.characterSize = 0.006f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Left;
            tm.richText = true;
            tm.color = new Color(0.4f, 1f, 0.6f);
            tm.text = "DEBUG";
            panel.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            panel.AddComponent<DebugPanel>();
        }

        // Keep the panel inside the HoloLens 2 field of view (~43 x 29 degrees):
        // closer to the center of view, smaller text, fewer log lines.
        var dp = panel.GetComponent<DebugPanel>();
        dp.distance = 1.0f;
        dp.height = 0.06f;
        dp.maxLogLines = 3;
        var tmesh = panel.GetComponent<TextMesh>();
        tmesh.characterSize = 0.0045f;
        tmesh.anchor = TextAnchor.MiddleCenter;
        AddIfMissing<PanelPlate>(panel);
        panel.GetComponent<PanelPlate>().plateMaterial = plateMat;

        // Help panel: two text columns + background plate. Hidden until "help".
        var help = GameObject.Find("HelpPanel");
        if (help != null) Object.DestroyImmediate(help);
        help = new GameObject("HelpPanel");
        var hp = help.AddComponent<HelpPanel>();
        hp.left = CreateText(help.transform, "Left", new Vector3(-0.005f, 0f, 0f), TextAnchor.MiddleRight);
        hp.right = CreateText(help.transform, "Right", new Vector3(0.025f, 0f, 0f), TextAnchor.MiddleLeft);
        help.AddComponent<PanelPlate>().plateMaterial = plateMat;
        help.GetComponent<PanelPlate>().padding = 0.02f;

        // Palm-up hand menu with MRTK buttons.
        var menu = GameObject.Find("HandMenu") ?? new GameObject("HandMenu");
        AddIfMissing<HandMenu>(menu);
        var buttonGuid = AssetDatabase.FindAssets("PressableButtonHoloLens2 t:Prefab")
            .Select(AssetDatabase.GUIDToAssetPath)
            .FirstOrDefault(p => p.EndsWith("/PressableButtonHoloLens2.prefab"));
        menu.GetComponent<HandMenu>().buttonPrefab = buttonGuid != null ? AssetDatabase.LoadAssetAtPath<GameObject>(buttonGuid) : null;
        Debug.Log("[HoloLensSetup] Hand menu button prefab: " + (buttonGuid ?? "NOT FOUND"));

        // Server light: tiny dot in the corner of the view (green ok / orange connecting / red offline)
        var lightGo = GameObject.Find("ServerLight") ?? new GameObject("ServerLight");
        AddIfMissing<ServerLight>(lightGo);
        lightGo.GetComponent<ServerLight>().material = GetOrCreateUnlitMaterial("ServerLight", Color.white, UnityEngine.Rendering.CullMode.Back);

        // Welcome card for new users (texts per app; same Welcome.cs everywhere)
        var welcomeGo = GameObject.Find("Welcome") ?? new GameObject("Welcome");
        AddIfMissing<Welcome>(welcomeGo);
        var welcome = welcomeGo.GetComponent<Welcome>();
        welcome.buttonPrefab = (buttonGuid != null ? AssetDatabase.LoadAssetAtPath<GameObject>(buttonGuid) : null);
        welcome.plateMaterial = plateMat;
        welcome.title = "BEM-VINDO AO HOLOSHAPES / WELCOME";
        welcome.textPt = "Crie formas 3D no ar e mexa nelas com a voz e as mãos.\n\n1. Diga \"add cube\" (ou sphere, cylinder, pyramid, cone)\n2. Pegue a forma com a mão (pinça) para mover e girar\n3. \"make it red\", \"bigger\", \"spin\", \"remove this\", \"undo\"\n4. \"assistant\" e fale em português (precisa do PC ligado)\n5. MENU: vire a palma da mão para você - aparece um botão MENU\n   no antebraço; toque nele com a outra mão ou olhe para ele 1 s\n\n\"help\" = todos os comandos   \"show debug\" = painel técnico";
        welcome.textEn = "Create 3D shapes in the air and move them with voice and hands.\n\n1. Say \"add cube\" (or sphere, cylinder, pyramid, cone)\n2. Grab a shape (pinch) to move and turn it\n3. \"make it red\", \"bigger\", \"spin\", \"remove this\", \"undo\"\n4. \"assistant\" and speak freely (needs the PC server)\n5. MENU: turn your palm toward you - a MENU button appears on\n   your forearm; touch it with the other hand or look at it 1 s\n\n\"help\" = all commands   \"show debug\" = technical panel";
        DisableDiagnostics(); // no MRTK CPU/FPS profiler window by default

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        Debug.Log("[HoloLensSetup] Scene components updated: " +
                  string.Join(", ", managerGo.GetComponents<Component>().Select(c => c.GetType().Name)));
    }

    /// <summary>
    /// MRTK's default HoloLens 2 profile shows the visual profiler (CPU / FPS / memory window) and is read-only:
    /// use a copy with the diagnostics system off.
    /// </summary>
    static void DisableDiagnostics()
    {
        var mrtk = Object.FindObjectOfType<MixedRealityToolkit>();
        if (mrtk == null) { Debug.LogWarning("[HoloLensSetup] MixedRealityToolkit not found in scene"); return; }
        const string path = "Assets/Profiles/HoloShapesConfigurationProfile.asset";
        var profile = AssetDatabase.LoadAssetAtPath<MixedRealityToolkitConfigurationProfile>(path);
        if (profile == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Profiles")) AssetDatabase.CreateFolder("Assets", "Profiles");
            profile = Object.Instantiate(mrtk.ActiveProfile);
            AssetDatabase.CreateAsset(profile, path);
        }
        var so = new SerializedObject(profile);
        so.FindProperty("enableDiagnosticsSystem").boolValue = false;
        so.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(profile);
        var mso = new SerializedObject(mrtk);
        mso.FindProperty("activeProfile").objectReferenceValue = profile;
        mso.ApplyModifiedPropertiesWithoutUndo();
        Debug.Log($"[HoloLensSetup] MRTK profile without diagnostics: {path}");
    }

    /// <summary>Shared material for spawned shapes: MRTK Standard shader (fast on HoloLens).</summary>
    static Material GetOrCreateShapeMaterial()
    {
        const string path = "Assets/Materials/ShapeMaterial.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (mat != null) return mat;
        if (!AssetDatabase.IsValidFolder("Assets/Materials")) AssetDatabase.CreateFolder("Assets", "Materials");
        var shader = Shader.Find("Mixed Reality Toolkit/Standard") ?? Shader.Find("Standard");
        mat = new Material(shader) { color = Color.white };
        AssetDatabase.CreateAsset(mat, path);
        Debug.Log($"[HoloLensSetup] Created {path} with shader {shader.name}");
        return mat;
    }

    // ---------------- app icon (Start menu tile, splash) ----------------

    /// <summary>
    /// Draws the HoloShapes icon (pyramid + sphere + cube on dark blue) at every size UWP needs
    /// and assigns it as the app's tile / logo / splash images.
    /// </summary>
    [MenuItem("HoloLens2/Generate App Icons")]
    public static void GenerateIcons()
    {
        const string dir = "Assets/Icons";
        if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.CreateFolder("Assets", "Icons");
        var images = new (PlayerSettings.WSAImageType type, PlayerSettings.WSAImageScale scale, int w, int h)[]
        {
            (PlayerSettings.WSAImageType.PackageLogo, PlayerSettings.WSAImageScale._100, 50, 50),
            (PlayerSettings.WSAImageType.PackageLogo, PlayerSettings.WSAImageScale._200, 100, 100),
            (PlayerSettings.WSAImageType.UWPSquare44x44Logo, PlayerSettings.WSAImageScale._100, 44, 44),
            (PlayerSettings.WSAImageType.UWPSquare44x44Logo, PlayerSettings.WSAImageScale._200, 88, 88),
            (PlayerSettings.WSAImageType.UWPSquare44x44Logo, PlayerSettings.WSAImageScale.Target256, 256, 256),
            (PlayerSettings.WSAImageType.UWPSquare71x71Logo, PlayerSettings.WSAImageScale._100, 71, 71),
            (PlayerSettings.WSAImageType.UWPSquare71x71Logo, PlayerSettings.WSAImageScale._200, 142, 142),
            (PlayerSettings.WSAImageType.UWPSquare150x150Logo, PlayerSettings.WSAImageScale._100, 150, 150),
            (PlayerSettings.WSAImageType.UWPSquare150x150Logo, PlayerSettings.WSAImageScale._200, 300, 300),
            (PlayerSettings.WSAImageType.UWPSquare310x310Logo, PlayerSettings.WSAImageScale._100, 310, 310),
            (PlayerSettings.WSAImageType.UWPWide310x150Logo, PlayerSettings.WSAImageScale._100, 310, 150),
            (PlayerSettings.WSAImageType.UWPWide310x150Logo, PlayerSettings.WSAImageScale._200, 620, 300),
            (PlayerSettings.WSAImageType.SplashScreenImage, PlayerSettings.WSAImageScale._100, 620, 300),
            (PlayerSettings.WSAImageType.SplashScreenImage, PlayerSettings.WSAImageScale._200, 1240, 600),
        };
        foreach (var img in images)
        {
            string path = $"{dir}/{img.type}_{img.scale.ToString().TrimStart('_')}_{img.w}x{img.h}.png";
            System.IO.File.WriteAllBytes(path, DrawIcon(img.w, img.h).EncodeToPNG());
            AssetDatabase.ImportAsset(path);
            PlayerSettings.WSA.SetVisualAssetsImage(path, img.type, img.scale);
        }
        PlayerSettings.WSA.tileBackgroundColor = IconBackground;
        PlayerSettings.WSA.splashScreenBackgroundColor = IconBackground;
        PlayerSettings.WSA.tileShortName = AppName;
        PlayerSettings.WSA.mediumTileShowName = true;
        Debug.Log($"[HoloLensSetup] App icons generated in {dir}");
    }

    static readonly Color IconBackground = new Color(0.04f, 0.09f, 0.20f);

    static Texture2D DrawIcon(int w, int h)
    {
        const int ss = 3; // supersampling for smooth edges
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        var px = new Color[w * h];
        float s = Mathf.Min(w, h) * 0.86f;            // artwork square, centered
        float ox = (w - s) / 2f, oy = (h - s) / 2f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Color acc = Color.clear;
                for (int sy = 0; sy < ss; sy++)
                    for (int sx = 0; sx < ss; sx++)
                    {
                        // u,v in 0..1 inside the artwork square, v = 0 at the TOP
                        float u = (x + (sx + 0.5f) / ss - ox) / s;
                        float v = 1f - (y + (sy + 0.5f) / ss - oy) / s;
                        acc += IconColor(u, v, (y + 0.5f) / h);
                    }
                px[y * w + x] = acc / (ss * ss);
            }
        tex.SetPixels(px);
        tex.Apply();
        return tex;
    }

    static Color IconColor(float u, float v, float gy)
    {
        // background: dark blue, slightly lighter at the top
        Color c = Color.Lerp(IconBackground, new Color(0.10f, 0.20f, 0.38f), gy);
        // pyramid (yellow), back left
        if (InTriangle(u, v, new Vector2(0.10f, 0.78f), new Vector2(0.36f, 0.20f), new Vector2(0.62f, 0.78f)))
            c = u < 0.36f ? new Color(1f, 0.80f, 0.15f) : new Color(0.85f, 0.62f, 0.05f);
        // sphere (cyan), back right, with a soft highlight
        float dx = u - 0.66f, dy = v - 0.42f, r = 0.22f;
        if (dx * dx + dy * dy < r * r)
        {
            float hl = Mathf.Clamp01(1f - Vector2.Distance(new Vector2(u, v), new Vector2(0.60f, 0.35f)) / r);
            c = Color.Lerp(new Color(0.10f, 0.65f, 0.85f), new Color(0.75f, 0.98f, 1f), hl * hl);
        }
        // cube (pink), front center: front face + top face
        if (u > 0.30f && u < 0.62f && v > 0.56f && v < 0.88f) c = new Color(1f, 0.31f, 0.64f);
        if (InQuad(u, v, new Vector2(0.30f, 0.56f), new Vector2(0.62f, 0.56f), new Vector2(0.72f, 0.46f), new Vector2(0.40f, 0.46f)))
            c = new Color(1f, 0.55f, 0.80f);
        if (InQuad(u, v, new Vector2(0.62f, 0.56f), new Vector2(0.72f, 0.46f), new Vector2(0.72f, 0.78f), new Vector2(0.62f, 0.88f)))
            c = new Color(0.80f, 0.18f, 0.48f);
        return c;
    }

    static bool InTriangle(float u, float v, Vector2 a, Vector2 b, Vector2 c)
    {
        var p = new Vector2(u, v);
        float d1 = Cross(p, a, b), d2 = Cross(p, b, c), d3 = Cross(p, c, a);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    static bool InQuad(float u, float v, Vector2 a, Vector2 b, Vector2 c, Vector2 d) =>
        InTriangle(u, v, a, b, c) || InTriangle(u, v, a, c, d);

    static float Cross(Vector2 p, Vector2 a, Vector2 b) => (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);

    /// <summary>MRTK Standard material without lighting (flat color), e.g. outlines and panel plates.</summary>
    static Material GetOrCreateUnlitMaterial(string name, Color color, UnityEngine.Rendering.CullMode cull)
    {
        string path = $"Assets/Materials/{name}.mat";
        var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
        bool isNew = mat == null;
        if (isNew)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Materials")) AssetDatabase.CreateFolder("Assets", "Materials");
            mat = new Material(Shader.Find("Mixed Reality Toolkit/Standard") ?? Shader.Find("Unlit/Color"));
        }
        mat.color = color;
        if (mat.HasProperty("_CullMode")) mat.SetFloat("_CullMode", (float)cull);
        if (mat.HasProperty("_DirectionalLight")) { mat.SetFloat("_DirectionalLight", 0f); mat.DisableKeyword("_DIRECTIONAL_LIGHT"); }
        if (mat.HasProperty("_SpecularHighlights")) { mat.SetFloat("_SpecularHighlights", 0f); mat.DisableKeyword("_SPECULAR_HIGHLIGHTS"); }
        if (isNew) AssetDatabase.CreateAsset(mat, path); else EditorUtility.SetDirty(mat);
        return mat;
    }

    static TextMesh CreateText(Transform parent, string name, Vector3 localPos, TextAnchor anchor)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        var tm = go.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        tm.font = font;
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        tm.fontSize = 48;
        tm.characterSize = 0.0036f;
        tm.anchor = anchor;
        tm.alignment = TextAlignment.Left;
        tm.richText = true;
        tm.color = Color.white;
        return tm;
    }

    static void AddIfMissing<T>(GameObject go) where T : Component
    {
        if (go.GetComponent<T>() == null) go.AddComponent<T>();
    }

    /// <summary>
    /// Batch build of the UWP Visual Studio solution into ./Build for the real HoloLens 2 (ARM64).
    /// Batch: Unity.exe -batchmode -quit -projectPath ... -buildTarget WSAPlayer -executeMethod HoloLensProjectSetup.BuildUwpArm64
    /// </summary>
    [MenuItem("HoloLens2/Build UWP (ARM64) into Build folder")]
    public static void BuildUwpArm64()
    {
        EditorUserBuildSettings.wsaArchitecture = "ARM64";
        EditorUserBuildSettings.wsaUWPSDK = "10.0.22621.0"; // 26100 lacks the WindowsMobile extension SDK
        EditorUserBuildSettings.wsaUWPBuildType = WSAUWPBuildType.D3D;

        // Bump the package version on every build so it installs as an UPDATE on the HoloLens
        // (an update keeps granted permissions such as the microphone; reinstalling resets them).
        var v = PlayerSettings.WSA.packageVersion;
        PlayerSettings.WSA.packageVersion = new System.Version(v.Major, v.Minor, v.Build + 1, 0);
        Debug.Log($"[HoloLensSetup] Package version {PlayerSettings.WSA.packageVersion}");

        // Unity never overwrites an existing app project (manifest, tile images) in the Build folder,
        // so remove it and let Unity regenerate it with the current version, capabilities and icons.
        string appProject = $"Build/{PlayerSettings.productName}";
        if (System.IO.Directory.Exists(appProject)) System.IO.Directory.Delete(appProject, true);

        var options = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = "Build",
            target = BuildTarget.WSAPlayer,
            targetGroup = BuildTargetGroup.WSA,
            options = BuildOptions.None,
        };
        var report = BuildPipeline.BuildPlayer(options);
        Debug.Log($"[HoloLensSetup] Build result: {report.summary.result}, errors: {report.summary.totalErrors}");

        // Unity keeps an existing Package.appxmanifest, so write the new version into it ourselves.
        string manifest = $"Build/{PlayerSettings.productName}/Package.appxmanifest";
        if (System.IO.File.Exists(manifest))
        {
            string xml = System.IO.File.ReadAllText(manifest);
            xml = System.Text.RegularExpressions.Regex.Replace(xml,
                $"(<Identity Name=\"{PlayerSettings.WSA.packageName}\"[^>]*Version=\")[0-9.]+\"",
                "${1}" + PlayerSettings.WSA.packageVersion + "\"");
            System.IO.File.WriteAllText(manifest, xml);
        }
        if (Application.isBatchMode && report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
            EditorApplication.Exit(1);
    }
}
