using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Alta.Inventory;
using Alta.Console;
using Alta.Chunks;
using Alta.Intelligence;
using Alta.Crafting;
using Alta.Pages;
using HarmonyLib;
using Alta;
using Alta.Caves;
using Alta.Impact;
using Alta.Networking;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(ReGuard.GuardMetalMod), "Re Guard", "1.4.3", "fizzjay")]
[assembly: MelonGame("Alta", "A Township Tale")]

namespace ReGuard
{
    public sealed class GuardMetalMod : MelonMod
    {
        internal const string Version = "1.4.3";

        private bool _applied;
        private bool _gaveUp;
        private int _attempts;
        private float _nextLook;

        public override void OnInitializeMelon()
        {
            Alta.Console.CommandService.CommandCollection.Collect(typeof(GuardMetalMod).Assembly);
            PhantomDrops.Install();
            GuardCraftLogging.Install();
            MelonLogger.Msg("Re Guard " + Version + " loaded - waiting for the game to build its own prefab list");
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            if (_applied || _gaveUp) return;
            Look("scene '" + sceneName + "'");
        }

        public override void OnUpdate()
        {
            if (_applied) GuardVisualAlignment.Tick();
            if (_applied && GuardRecipe.Done || _gaveUp) return;

            float now = Time.unscaledTime;
            if (now < _nextLook) return;
            _nextLook = now + 1f;

            if (_applied) GuardRecipe.TryRegister(GuardLocator.Find("crafting update"));
            else Look("update");
        }

        private void Look(string stage)
        {
            try
            {
                GameObject prefab = GuardLocator.Find(stage);
                if (prefab == null) return;

                _applied = GuardMetalizer.Apply(prefab);
                if (_applied)
                {
                    PhantomCore.Register(prefab);
                    GuardGlyph.Register(prefab);
                            GuardRecipe.TryRegister(prefab);
                    MelonLogger.Msg("Re Guard: finished - the Phantom Guard now uses whichever metal it carries");
                    return;
                }

                _attempts++;
                if (_attempts >= 3)
                {
                    _gaveUp = true;
                    MelonLogger.Error("Re Guard: giving up after " + _attempts + " tries - see the lines above");
                }
            }
            catch (Exception e)
            {
                MelonLogger.Error("Re Guard: " + stage + " threw " + e.GetType().Name + ": " + e.Message);
                MelonLogger.Error(e.StackTrace);
            }
        }
    }

    internal static class GuardLocator
    {
        public const uint NetworkId = 6940;
        private const string PrefabName = "Phantom Guard";

        private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly string[] ResourcePaths =
        {
            "network prefabs/crafting/guards/Phantom Guard",
            "network prefabs/crafting/guards/PhantomGuard",
            "network prefabs/crafting/weapons/Phantom Guard",
            "network prefabs/props/combat/Phantom Guard",
            "network prefabs/props/combat/Guard",
        };

        private static FieldInfo _mapField;
        private static bool _mapFieldChecked;
        private static bool _mapReady;
        private static GameObject _resolved;
        private static float _nextWaitLog;
        private static float _nextMissLog;
        private static int _waitCount;

        public static GameObject Find(string stage)
        {
            if (_resolved != null) return _resolved;

            GameObject found = FromPrefabMap(stage);

            if (found == null && _mapReady) found = FromResources();

            _resolved = found;
            return found;
        }

        private static Dictionary<uint, NetworkPrefab> PrefabMap()
        {
            if (!_mapFieldChecked)
            {
                _mapFieldChecked = true;
                _mapField = typeof(PrefabManager).GetField("prefabMap", StaticMembers);
                if (_mapField == null)
                {
                    MelonLogger.Error("Re Guard: PrefabManager.prefabMap no longer exists in this game build");
                }
            }

            if (_mapField == null) return null;

            try
            {
                return _mapField.GetValue(null) as Dictionary<uint, NetworkPrefab>;
            }
            catch (Exception e)
            {
                MelonLogger.Error("Re Guard: reading PrefabManager.prefabMap threw " + e.GetType().Name + ": " + e.Message);
                return null;
            }
        }

        private static GameObject FromPrefabMap(string stage)
        {
            Dictionary<uint, NetworkPrefab> map = PrefabMap();

            if (map == null || map.Count == 0)
            {
                ReportWaiting(stage);
                return null;
            }

            _mapReady = true;

            NetworkPrefab prefab;
            if (map.TryGetValue(NetworkId, out prefab) && prefab != null && prefab.Entity != null)
            {
                GameObject hit = prefab.Entity.gameObject;
                MelonLogger.Msg("Re Guard: guard prefab found as network id " + NetworkId + " ('" + hit.name + "')");
                return hit;
            }

            foreach (KeyValuePair<uint, NetworkPrefab> pair in map)
            {
                NetworkPrefab candidate = pair.Value;
                if (candidate == null || candidate.Entity == null) continue;

                GameObject hit = candidate.Entity.gameObject;
                if (hit.name == PrefabName || candidate.name == PrefabName)
                {
                    MelonLogger.Msg("Re Guard: guard prefab found by name as network id " + pair.Key + " ('" + hit.name + "')");
                    return hit;
                }
            }

            float now = Time.unscaledTime;
            if (now >= _nextMissLog)
            {
                _nextMissLog = now + 30f;
                MelonLogger.Warning("Re Guard: the prefab list is ready (" + map.Count + " prefabs) but network id " + NetworkId
                    + " is not the guard and nothing is named '" + PrefabName + "'");
            }

            return null;
        }

        private static GameObject FromResources()
        {
            foreach (string path in ResourcePaths)
            {
                GameObject hit;
                try
                {
                    hit = Resources.Load<GameObject>(path);
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("Re Guard: Resources.Load('" + path + "') threw " + e.GetType().Name);
                    continue;
                }

                if (hit == null) continue;

                MelonLogger.Warning("Re Guard: guard prefab found at '" + path + "' instead of in the prefab map - this copy may not be the one the game spawns");
                return hit;
            }

            return null;
        }

        private static void ReportWaiting(string stage)
        {
            float now = Time.unscaledTime;
            if (now < _nextWaitLog) return;

            _nextWaitLog = now + 15f;
            _waitCount++;
            MelonLogger.Msg("Re Guard: still waiting for the game's prefab list (" + stage + ", check " + _waitCount + ")");
        }
    }

    internal static class GuardMetalizer
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static Distribution _metalDistribution;
        private static bool _metalDistributionLoaded;

        public static bool Apply(GameObject prefab)
        {

            NetworkEntity entity = FindComponent<NetworkEntity>(prefab);
            PhysicalMaterialPart part = FindComponent<PhysicalMaterialPart>(prefab);

            if (part == null)
            {
                if (entity == null)
                {
                    MelonLogger.Error("Re Guard: '" + prefab.name + "' has no NetworkEntity, so a PhysicalMaterialPart cannot be registered on it");
                    return false;
                }

                part = prefab.AddComponent<PhysicalMaterialPart>();
                if (part == null)
                {
                    MelonLogger.Error("Re Guard: could not add PhysicalMaterialPart to '" + prefab.name + "'");
                    return false;
                }

                MelonLogger.Msg("Re Guard: '" + prefab.name + "' had no PhysicalMaterialPart - added one the way Enough Iron! does");
                Configure(part, entity, prefab, true);
                return true;
            }

            MelonLogger.Msg("Re Guard: '" + prefab.name + "' already carries PhysicalMaterialPart on '" + part.gameObject.name
                + "' - fixing that one up instead of adding a second one");

            if (entity == null) entity = FindComponent<NetworkEntity>(part.gameObject);
            Configure(part, entity, prefab, false);
            return true;
        }

        private static void Configure(PhysicalMaterialPart part, NetworkEntity entity, GameObject prefab, bool fresh)
        {
            PhysicalMaterial material = Read<PhysicalMaterial>(part, "physicalMaterial");
            object channelBox = Read(part, "materialChannel");
            PhysicalMaterialChannel channel = channelBox is PhysicalMaterialChannel
                ? (PhysicalMaterialChannel)channelBox
                : PhysicalMaterialChannel.A;

            if (material == null)
            {
                material = Iron();
                if (material != null) Write(part, "physicalMaterial", material);
            }

            Distribution distribution = Read<Distribution>(part, "materialDistribution");
            if (distribution == null)
            {
                Distribution metal = MetalDistribution();
                if (metal != null)
                {
                    if (Write(part, "materialDistribution", metal))
                    {
                        MelonLogger.Msg("Re Guard: gave the guard '" + metal.name + "' so it can be any metal");
                    }
                }
                else
                {
                    MelonLogger.Warning("Re Guard: 'distributions/Metal Material Distribution' could not be loaded, so the guard keeps its baked metal");
                }
            }
            else
            {
                MelonLogger.Msg("Re Guard: guard already uses distribution '" + distribution.name + "'");
            }

            Renderer[] renderers = Read<Renderer[]>(part, "renderers");
            if (renderers != null && renderers.Length > 0)
            {
                List<Renderer> metalOnly = new List<Renderer>();
                foreach (Renderer renderer in renderers)
                    if (renderer != null && !IsOrb(renderer.gameObject.name)) metalOnly.Add(renderer);
                if (metalOnly.Count != renderers.Length)
                {
                    renderers = metalOnly.ToArray();
                    Write(part, "renderers", renderers);
                    MelonLogger.Msg("Re Guard: preserved the Phantom Orb's original material");
                }
            }
            bool wired = false;
            if (renderers == null || renderers.Length == 0)
            {
                renderers = PickMetalRenderers(prefab);
                if (renderers.Length == 0)
                {
                    MelonLogger.Error("Re Guard: the guard has no renderers at all, so there is nothing to retexture");
                    return;
                }

                if (Write(part, "renderers", renderers))
                {
                    wired = true;
                    MelonLogger.Msg("Re Guard: wired " + renderers.Length + " guard renderer(s) to the part");
                }
            }
            else
            {
                MelonLogger.Msg("Re Guard: guard already had " + renderers.Length + " renderer(s) wired to the part");
            }

            if (wired)
            {
                channel = PhysicalMaterialChannel.A;
                Write(part, "materialChannel", channel);
                MelonLogger.Msg("Re Guard: set the guard's material channel to A (the metal channel)");
            }

            if (!part.enabled)
            {
                part.enabled = true;
                MelonLogger.Msg("Re Guard: the guard's PhysicalMaterialPart was disabled, so it was switched on");
            }

            if (fresh)
            {
                Write(part, "impactors", new ImpactGenerator[0]);
                Write(part, "listenToPhysicalMaterial", new MonoBehaviour[0]);

                DurabilityModule durability = FindComponent<DurabilityModule>(prefab);
                if (durability != null) Write(part, "durabilityModule", durability);
            }

            if (entity != null)
            {
                EnsureRegistered(entity, part);
                if (Read<NetworkEntity>(part, "entity") == null) Write(part, "entity", entity);
            }

            Retexture(part, material, channel, renderers);
            Report(part, prefab);
        }

        private static void Retexture(PhysicalMaterialPart part, PhysicalMaterial material, PhysicalMaterialChannel channel, Renderer[] renderers)
        {
            if (material == null || renderers == null || renderers.Length == 0) return;

            Material target;
            try
            {
                target = material.GetMaterial(channel);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Re Guard: reading the material for '" + material.name + "' threw " + e.GetType().Name + ": " + e.Message);
                return;
            }

            if (target == null)
            {
                MelonLogger.Warning("Re Guard: '" + material.name + "' has no material on channel " + channel);
                return;
            }

            int painted = 0;
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) continue;

                try
                {
                    renderer.sharedMaterial = target;
                    painted++;
                }
                catch (Exception e)
                {
                    MelonLogger.Warning("Re Guard: could not texture '" + renderer.gameObject.name + "' (" + e.GetType().Name + ")");
                }
            }

            MelonLogger.Msg("Re Guard: textured " + painted + " renderer(s) with '" + target.name + "' (" + material.name + ")");
        }

        private static void EnsureRegistered(NetworkEntity entity, PhysicalMaterialPart part)
        {
            MonoBehaviour[] behaviours = Read<MonoBehaviour[]>(entity, "networkEntityBehaviours");

            if (behaviours != null)
            {
                foreach (MonoBehaviour behaviour in behaviours)
                {
                    if (behaviour == part) return;
                }
            }

            List<MonoBehaviour> merged = new List<MonoBehaviour>();
            if (behaviours != null)
            {
                foreach (MonoBehaviour behaviour in behaviours)
                {
                    if (behaviour != null) merged.Add(behaviour);
                }
            }

            merged.Add(part);

            if (Write(entity, "networkEntityBehaviours", merged.ToArray()))
            {
                Write(entity, "hasNetworkBehaviours", true);
                MelonLogger.Msg("Re Guard: registered the guard's PhysicalMaterialPart with its NetworkEntity");
            }
        }

        private static Renderer[] PickMetalRenderers(GameObject prefab)
        {
            Renderer[] everything = prefab.GetComponentsInChildren<Renderer>(true);
            List<Renderer> picked = new List<Renderer>();

            foreach (Renderer renderer in everything)
            {
                if (renderer == null) continue;
                if (LooksMetal(renderer.gameObject.name)) picked.Add(renderer);
            }

            if (picked.Count == 0)
            {
                MelonLogger.Warning("Re Guard: no renderer name looked metal, falling back to every renderer that is not a wrap/grip");

                foreach (Renderer renderer in everything)
                {
                    if (renderer == null) continue;
                    if (!WrapLike(renderer.gameObject.name) && !IsOrb(renderer.gameObject.name)) picked.Add(renderer);
                }
            }

            return picked.ToArray();
        }

        private static bool LooksMetal(string rendererName)
        {
            if (WrapLike(rendererName) || IsOrb(rendererName)) return false;

            string name = rendererName.ToLowerInvariant();
            return name.Contains("metal") || name.Contains("guard") || name.Contains("phantom");
        }

        private static bool IsOrb(string rendererName)
        {
            return rendererName.StartsWith("Phantom_orb_LOD", StringComparison.OrdinalIgnoreCase);
        }

        private static bool WrapLike(string rendererName)
        {
            string name = rendererName.ToLowerInvariant();
            return name.Contains("wrap") || name.Contains("cloth") || name.Contains("leather")
                || name.Contains("grip") || name.Contains("rope") || name.Contains("cord")
                || name.Contains("strap") || name.Contains("binding") || name.Contains("string");
        }

        private static void Report(PhysicalMaterialPart part, GameObject prefab)
        {
            PhysicalMaterial material = Read<PhysicalMaterial>(part, "physicalMaterial");
            object channelBox = Read(part, "materialChannel");
            PhysicalMaterialChannel channel = channelBox is PhysicalMaterialChannel
                ? (PhysicalMaterialChannel)channelBox
                : PhysicalMaterialChannel.A;
            Distribution distribution = Read<Distribution>(part, "materialDistribution");
            Renderer[] renderers = Read<Renderer[]>(part, "renderers");

            MelonLogger.Msg("Re Guard: guard part on '" + part.gameObject.name + "' is now metal '" + Name(material)
                + "', channel " + channel
                + ", distribution '" + Name(distribution)
                + "', renderers " + (renderers == null ? 0 : renderers.Length)
                + ", enabled " + part.enabled);

        }

        private static string Name(UnityEngine.Object o)
        {
            return o != null ? o.name : "none";
        }

        private static Distribution MetalDistribution()
        {
            if (_metalDistributionLoaded) return _metalDistribution;
            _metalDistributionLoaded = true;

            try
            {
                _metalDistribution = Resources.Load<Distribution>("distributions/Metal Material Distribution");
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Re Guard: loading the metal distribution threw " + e.GetType().Name + ": " + e.Message);
            }

            return _metalDistribution;
        }

        private static PhysicalMaterial Iron()
        {
            try
            {
                return HashedGeneralValue<PhysicalMaterial>.Get(1u);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Re Guard: looking up iron threw " + e.GetType().Name + ": " + e.Message);
                return null;
            }
        }

        private static T FindComponent<T>(GameObject root) where T : Component
        {
            T found = root.GetComponent<T>();
            if (found != null) return found;

            return root.GetComponentInChildren<T>(true);
        }

        private static object Read(object target, string name)
        {
            FieldInfo field = Field(target.GetType(), name);
            if (field == null) return null;

            try
            {
                return field.GetValue(target);
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Re Guard: reading '" + name + "' from " + target.GetType().Name + " threw " + e.GetType().Name);
                return null;
            }
        }

        private static T Read<T>(object target, string name) where T : class
        {
            return Read(target, name) as T;
        }

        private static bool Write(object target, string name, object value)
        {
            FieldInfo field = Field(target.GetType(), name);
            if (field == null)
            {
                MelonLogger.Warning("Re Guard: " + target.GetType().Name + " has no field '" + name + "' in this game build");
                return false;
            }

            try
            {
                field.SetValue(target, value);
                return true;
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Re Guard: could not set '" + name + "' on " + target.GetType().Name + ": " + e.Message);
                return false;
            }
        }

        private static FieldInfo Field(Type type, string name)
        {
            while (type != null)
            {
                FieldInfo field = type.GetField(name, Members);
                if (field != null) return field;

                type = type.BaseType;
            }

            return null;
        }
    }
    internal static class GuardGlyph
    {
        internal const uint GlyphId = 52423;
        internal static Glyph Glyph;
        private static bool attempted;
        internal static void Register(GameObject guard)
        {
            if (attempted) return;
            attempted = true;
            try
            {
                HashedGeneralValue<Glyph>.CheckItems();
                var t = typeof(HashedGeneralValue<Glyph>);
                var f = t.GetField("items", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                var by = t.GetField("itemsByName", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                var items = f == null ? null : f.GetValue(null) as System.Collections.IDictionary;
                var names = by == null ? null : by.GetValue(null) as System.Collections.IDictionary;
                if (items == null || items.Contains(GlyphId) || (names != null && names.Contains("Phantom Guard Glyph")))
                    throw new InvalidOperationException("glyph table unavailable or glyph id/name already used");
                Pickup pickup = guard.GetComponent<Pickup>();
                Glyph like = pickup != null && pickup.Item != null ? pickup.Item.Glyph : null;
                if (like == null) foreach (object obj in items.Values) { like = obj as Glyph; if (like != null) break; }
                if (like == null) throw new InvalidOperationException("no vanilla glyph template");
                byte[] png;
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("phantom-guard-glyph.png"))
                {
                    if (stream == null) throw new FileNotFoundException("embedded phantom-guard-glyph.png");
                    using (var bytes = new MemoryStream()) { stream.CopyTo(bytes); png = bytes.ToArray(); }
                }
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                texture.name = "Phantom Guard Glyph";
                if (!ImageConversion.LoadImage(texture, png, false)) throw new InvalidOperationException("glyph PNG decode failed");
                texture.wrapMode = TextureWrapMode.Clamp;
                UnityEngine.Object.DontDestroyOnLoad(texture);
                float ppu = 100f;
                if (like.Sprite != null && like.Sprite.rect.width > 0f) ppu = like.Sprite.pixelsPerUnit * texture.width / like.Sprite.rect.width;
                Sprite sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), ppu);
                sprite.name = "Phantom Guard Glyph";
                UnityEngine.Object.DontDestroyOnLoad(sprite);
                Glyph glyph = UnityEngine.Object.Instantiate(like);
                glyph.name = "Phantom Guard Glyph";
                Type cls = glyph.GetType(); FieldInfo hash = null;
                while (cls != null && hash == null) { hash = cls.GetField("hash", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); cls = cls.BaseType; }
                if (hash == null) throw new MissingFieldException("Glyph.hash");
                hash.SetValue(glyph, unchecked((int)GlyphId));
                typeof(Glyph).GetField("sprite", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(glyph, sprite);
                UnityEngine.Object.DontDestroyOnLoad(glyph);
                items[GlyphId] = glyph;
                if (names != null) names[glyph.name] = glyph;
                Glyph = glyph;
                MelonLogger.Msg("Re Guard: registered Phantom Guard Glyph " + GlyphId + " (" + texture.width + "x" + texture.height + "); no recipe installed yet");
            }
            catch (Exception e) { MelonLogger.Error("Re Guard: glyph registration failed: " + e); }
        }
    }

    internal static class GuardCraftLogging
    {
        internal static void Install()
        {
            try
            {
                var harmony = new HarmonyLib.Harmony("reguard.crafting.diagnostics");
                var finish = AccessTools.DeclaredMethod(typeof(GenericCraftingProject), "Alta.Crafting.IProject.SetupResult");
                var release = AccessTools.DeclaredMethod(typeof(GenericCraftingComponent), "Alta.Crafting.IGenericCraftingComponent.Released");
                if (finish != null) harmony.Patch(finish, postfix: new HarmonyMethod(typeof(GuardCraftLogging), "AfterResult"));
                if (release != null) harmony.Patch(release, prefix: new HarmonyMethod(typeof(GuardCraftLogging), "BeforeRelease"));
                MelonLogger.Msg("Re Guard: crafting logs installed result=" + (finish != null) + " ingredient=" + (release != null));
            }
            catch (Exception e) { MelonLogger.Error("Re Guard: crafting logging hook failed: " + e); }
        }
        private static void BeforeRelease(GenericCraftingComponent __instance)
        {
            try
            {
                if (!NetworkSceneManager.IsServer || __instance == null || __instance.Entity == null || __instance.Entity.Prefab == null) return;
                if (__instance.Entity.Prefab.Hash == 52420)
                    MelonLogger.Msg("Re Guard: Phantom Core released near crafting station; acceptance will depend on active recipe and position");
            }
            catch (Exception e) { MelonLogger.Warning("Re Guard: crafting ingredient log failed: " + e.Message); }
        }
        private static void AfterResult(GenericCraftingResult __0)
        {
            try
            {
                if (!NetworkSceneManager.IsServer || __0 == null || __0.Entity == null || __0.Entity.Prefab == null || __0.Entity.Prefab.Hash != 52424) return;
                foreach (var pair in __0.Parts)
                    MelonLogger.Msg("Re Guard: crafted guard material slot=" + pair.Key + " material=" + (pair.Value != null && pair.Value.PhysicalMaterial != null ? pair.Value.PhysicalMaterial.name : "none"));
            }
            catch (Exception e) { MelonLogger.Warning("Re Guard: crafted-result logging failed: " + e.Message); }
        }
    }

    internal static class GuardVisualAlignment
    {
        private static float nextCheck;
        private static bool failed;
        private static float nextRepairLog;
        private const float MaxSeparation = 0.35f;
        private static readonly string[] Levels = { "LOD0", "LOD1", "LOD2" };

        private static Transform FindMesh(GameObject root, string name)
        {
            foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
                if (filter != null && string.Equals(filter.name, name, StringComparison.OrdinalIgnoreCase)) return filter.transform;
            return null;
        }

        internal static void Tick()
        {
            if (failed || Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 5f;
            try
            {
                GameObject reference = GuardLocator.Find("visual alignment");
                if (reference == null) return;
                var referenceFilter = FindMesh(reference, "Phantom_guard_LOD1");
                if (referenceFilter == null || referenceFilter.GetComponent<MeshFilter>().sharedMesh == null) return;
                foreach (var prefab in UnityEngine.Object.FindObjectsOfType<NetworkPrefab>())
                {
                    if (prefab == null || prefab.gameObject == null || !prefab.gameObject.activeInHierarchy) continue;
                    string name = prefab.gameObject.name;
                    if (name != "Phantom Guard(Clone)" && name != "Crafted Phantom Guard(Clone)") continue;
                    foreach (string level in Levels)
                    {
                        Transform refBody = FindMesh(reference, "Phantom_guard_" + level);
                        Transform body = FindMesh(prefab.gameObject, "Phantom_guard_" + level);
                        if (refBody == null || body == null) continue;
                        Align(prefab.gameObject, reference, body, refBody, "Phantom_orb_" + level);
                        Align(prefab.gameObject, reference, body, refBody, "Phantom_orb_ring_" + level);
                    }
                }
            }
            catch (Exception e)
            {
                failed = true;
                MelonLogger.Warning("Re Guard: visual alignment checks disabled: " + e.Message);
            }
        }

        private static void Align(GameObject instance, GameObject reference, Transform body, Transform referenceBody, string meshName)
        {
            Transform visual = FindMesh(instance, meshName);
            Transform original = FindMesh(reference, meshName);
            if (visual == null || original == null || visual.parent == null || original.parent == null) return;
            if (visual.parent.name != original.parent.name || visual.GetComponent<Rigidbody>() != null || visual.GetComponent<NetworkEntity>() != null) return;
            Vector3 relative = referenceBody.InverseTransformPoint(original.position);
            Vector3 target = body.TransformPoint(relative);
            float distance = Vector3.Distance(visual.position, target);
            if (distance <= MaxSeparation || float.IsNaN(distance) || float.IsInfinity(distance)) return;
            visual.position = target;
            if (Time.unscaledTime >= nextRepairLog)
            {
                nextRepairLog = Time.unscaledTime + 30f;
                MelonLogger.Warning("Re Guard: corrected displaced visual " + meshName + " on " + instance.name + " (" + distance.ToString("F2") + " m); no physics or network transforms changed");
            }
        }
    }

    internal static class GuardRecipe
    {
        const uint PrefabId = 52424, ItemId = 52425, RecipeId = 52426;
        const int CorePiece = 52430, BodyPiece = 52431, RingPiece = 52432;
        internal static bool Done;
        static float nextLog;
        static GameObject holder;
        static object CloneManaged(object value) { return AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(value, null); }
        static FieldInfo Field(Type type, string name)
        {
            while (type != null) { var f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly); if (f != null) return f; type = type.BaseType; }
            throw new MissingFieldException(name);
        }
        static void Set(object obj, string name, object value) { Field(obj.GetType(), name).SetValue(obj, value); }
        static System.Collections.IDictionary Table<T>() where T : HashedGeneralValue<T>
        {
            HashedGeneralValue<T>.CheckItems();
            return Field(typeof(HashedGeneralValue<T>), "items").GetValue(null) as System.Collections.IDictionary;
        }
        static System.Collections.IDictionary Names<T>() where T : HashedGeneralValue<T>
        { return Field(typeof(HashedGeneralValue<T>), "itemsByName").GetValue(null) as System.Collections.IDictionary; }
        static GenericCraftingPieceDefinition Piece(GenericCraftingPieceDefinition template, Item source, int hash, int result, int level)
        {
            var p = (GenericCraftingPieceDefinition)CloneManaged(template);
            p.source = source; p.hash = hash; p.resultHash = result; p.level = level;
            p.nailSettings = (NailSettings)CloneManaged(template.nailSettings);
            p.nailSettings.nails = new SerializedTransform[0];
            return p;
        }
        static void StationPreview(GenericCraftingPieceDefinition piece, GameObject guard, string meshName)
        {
            foreach (var filter in guard.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter == null || !string.Equals(filter.name, meshName, StringComparison.OrdinalIgnoreCase)) continue;
                var root = guard.transform; var t = filter.transform;
                var pose = (SerializedTransform)CloneManaged(piece.position);
                pose.position = root.InverseTransformPoint(t.position) + new Vector3(0f, 0.15f, 0f);
                pose.rotation = Quaternion.Inverse(root.rotation) * t.rotation;
                Vector3 rs = root.lossyScale, ts = t.lossyScale;
                pose.scale = new Vector3(Math.Abs(rs.x) < 0.0001f ? 1f : ts.x / rs.x, Math.Abs(rs.y) < 0.0001f ? 1f : ts.y / rs.y, Math.Abs(rs.z) < 0.0001f ? 1f : ts.z / rs.z);
                piece.position = pose;
                if (filter.sharedMesh != null) piece.mesh = filter.sharedMesh;
                MelonLogger.Msg("Re Guard: station preview " + meshName + " mesh=" + (filter.sharedMesh != null ? filter.sharedMesh.name : "stripped; donor fallback") + " pos=" + pose.position + " scale=" + pose.scale + "; collider=bag donor");
                return;
            }
            MelonLogger.Warning("Re Guard: station preview missing " + meshName + "; retaining donor mesh and pose");
        }
        internal static void TryRegister(GameObject guard)
        {
            if (Done || guard == null) return;
            if (GuardGlyph.Glyph == null || PhantomCore.Template == null)
            {
                if (Time.unscaledTime >= nextLog) { nextLog = Time.unscaledTime + 30f; MelonLogger.Warning("Re Guard: crafting waiting for glyph=" + (GuardGlyph.Glyph != null) + " core=" + (PhantomCore.Template != null)); }
                return;
            }
            bool publishedPrefab = false, publishedItem = false, publishedRecipe = false;
            try
            {
                var map = Field(typeof(PrefabManager), "prefabMap").GetValue(null) as Dictionary<uint, NetworkPrefab>;
                var items = Table<Item>(); var recipes = Table<GenericCraftingRecipe>();
                if (map == null || items == null || recipes == null || recipes.Count == 0 || !items.Contains(52421u)) return;
                var existingItemNames = Names<Item>(); var existingRecipeNames = Names<GenericCraftingRecipe>();
                if ((existingItemNames != null && existingItemNames.Contains("Crafted Phantom Guard")) || (existingRecipeNames != null && existingRecipeNames.Contains("Phantom Guard Crafting Recipe")) || map.ContainsKey(PrefabId) || items.Contains(ItemId) || recipes.Contains(RecipeId)) throw new InvalidOperationException("crafted guard prefab/item/recipe hash collision");
                GenericCraftingRecipe donor = null;
                foreach (GenericCraftingRecipe r in recipes.Values)
                    if (r != null && r.name == "Standard Bag Crafting Recipe") { donor = r; break; }
                if (donor == null || donor.Pieces == null || donor.Pieces.Length <= 3)
                {
                    if (Time.unscaledTime >= nextLog) { nextLog = Time.unscaledTime + 30f; MelonLogger.Warning("Re Guard: waiting for Standard Bag Crafting Recipe with piece 3"); }
                    return;
                }
                GenericCraftingPieceDefinition meshPiece = donor.Pieces[3];
                if (meshPiece == null || meshPiece.source == null || meshPiece.source.name != "Hard Metal Small Bits" || meshPiece.nailSettings == null || meshPiece.position == null)
                    throw new InvalidOperationException("bag recipe piece 3 is not a usable Hard Metal Small Bits template");
                MelonLogger.Msg("Re Guard: crafting donor Standard Bag Crafting Recipe piece 3, ingredient " + meshPiece.source.name + ", visual mesh=" + (meshPiece.mesh != null ? meshPiece.mesh.name : "stripped/headless"));
                var vanilla = guard.GetComponent<NetworkPrefab>(); var pickup = guard.GetComponent<Pickup>();
                if (vanilla == null || pickup == null || pickup.Item == null) throw new InvalidOperationException("guard missing network prefab or item");
                var core = items[52421u] as Item;
                var item = UnityEngine.Object.Instantiate(pickup.Item); item.name = "Crafted Phantom Guard";
                Set(item, "hash", unchecked((int)ItemId)); Set(item, "prefabHash", PrefabId); Set(item, "glyph", GuardGlyph.Glyph);
                UnityEngine.Object.DontDestroyOnLoad(item);
                holder = new GameObject("Re Guard crafted templates"); holder.SetActive(false); UnityEngine.Object.DontDestroyOnLoad(holder);
                var clone = UnityEngine.Object.Instantiate(vanilla, holder.transform, false); clone.name = "Crafted Phantom Guard";
                Set(clone, "hash", unchecked((int)PrefabId)); Set(clone.GetComponent<Pickup>(), "item", item);
                var entity = clone.GetComponent<NetworkEntity>(); var body = clone.GetComponentInChildren<PhysicalMaterialPart>(true);
                if (entity == null || body == null) throw new InvalidOperationException("guard has no network entity or material part");
                var bodies = new List<Renderer>(); var rings = new List<Renderer>();
                foreach (var r in clone.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    if (r.name.StartsWith("Phantom_orb_ring_LOD", StringComparison.OrdinalIgnoreCase)) rings.Add(r);
                    else if (r.name.StartsWith("Phantom_guard_", StringComparison.OrdinalIgnoreCase)) bodies.Add(r);
                }
                Set(body, "renderers", bodies.ToArray());
                var ringObject = new GameObject("Re Guard ring material entity");
                ringObject.transform.SetParent(clone.transform, false);
                var ringEntity = ringObject.AddComponent<NetworkEntity>();
                foreach (var embedded in clone.Embedded)
                    if (embedded != null && embedded.Hash == 52433) throw new InvalidOperationException("embedded ring entity hash collision");
                Set(ringEntity, "hash", 52433); Set(ringEntity, "embeddedId", clone.Embedded.Count);
                clone.Embedded.Add(ringEntity);
                Set(clone, "embeddedHashes", null);
                var ring = ringObject.AddComponent<PhysicalMaterialPart>();
                Set(ringEntity, "networkEntityBehaviours", new MonoBehaviour[] { ring }); Set(ringEntity, "hasNetworkBehaviours", true);
                Set(ring, "entity", ringEntity); Set(ring, "physicalMaterial", Field(typeof(PhysicalMaterialPart), "physicalMaterial").GetValue(body));
                Set(ring, "materialDistribution", Field(typeof(PhysicalMaterialPart), "materialDistribution").GetValue(body));
                Set(ring, "materialChannel", PhysicalMaterialChannel.A); Set(ring, "renderers", rings.ToArray());
                Set(ring, "impactors", new ImpactGenerator[0]); Set(ring, "listenToPhysicalMaterial", new MonoBehaviour[0]);
                var result = clone.gameObject.AddComponent<GenericCraftingResult>(); Set(result, "entity", entity);
                Set(result, "hashes", new int[] { BodyPiece, RingPiece }); Set(result, "parts", new PhysicalMaterialPart[] { body, ring });
                result.Parts.Clear(); result.Parts.Add(BodyPiece, body); result.Parts.Add(RingPiece, ring);
                var behaviours = new List<MonoBehaviour>((MonoBehaviour[])Field(typeof(NetworkEntity), "networkEntityBehaviours").GetValue(entity) ?? new MonoBehaviour[0]);
                behaviours.Add(result); Set(entity, "networkEntityBehaviours", behaviours.ToArray()); Set(entity, "hasNetworkBehaviours", true);
                var recipe = UnityEngine.Object.Instantiate(donor); recipe.name = "Phantom Guard Crafting Recipe"; UnityEngine.Object.DontDestroyOnLoad(recipe);
                Set(recipe, "hash", unchecked((int)RecipeId)); Set(recipe, "resultHash", PrefabId);
                var coreDef = Piece(meshPiece, core, CorePiece, 0, 0);
                var bodyDef = Piece(meshPiece, meshPiece.source, BodyPiece, BodyPiece, 1);
                var ringDef = Piece(meshPiece, meshPiece.source, RingPiece, RingPiece, 2);
                StationPreview(coreDef, guard, "Phantom_orb_LOD1");
                StationPreview(bodyDef, guard, "Phantom_guard_LOD1");
                StationPreview(ringDef, guard, "Phantom_orb_ring_LOD1");
                Set(recipe, "pieces", new[] { coreDef, bodyDef, ringDef });
                Set(recipe, "uniqueGlyphs", new Glyph.Positioning[0]);
                map.Add(PrefabId, clone); publishedPrefab = true; items.Add(ItemId, item); publishedItem = true; var itemNames = Names<Item>(); if (itemNames != null) itemNames[item.name] = item;
                recipes.Add(RecipeId, recipe); publishedRecipe = true; var recipeNames = Names<GenericCraftingRecipe>(); if (recipeNames != null) recipeNames[recipe.name] = recipe;
                Field(typeof(GenericCraftingRecipe), "mappedResult").SetValue(null, null);
                int books = 0;
                foreach (PageCollection book in HashedGeneralValue<PageCollection>.All)
                {
                    if (book == null) continue;
                    var f = Field(book.GetType(), "pageBases"); var pages = f.GetValue(book) as UnityEngine.Object[];
                    if (pages == null || Array.IndexOf(pages, donor) < 0) continue;
                    var list = new List<UnityEngine.Object>(pages); list.Add(recipe); f.SetValue(book, list.ToArray()); books++;
                }
                Done = true;
                MelonLogger.Msg("Re Guard: CRAFTING REGISTERED recipe=" + RecipeId + " output=" + PrefabId + " item=" + ItemId + " glyph=" + GuardGlyph.GlyphId + " books=" + books);
                MelonLogger.Msg("Re Guard: ingredients: level 0 Phantom Core item 52421; level 1 " + meshPiece.source.name + " -> body " + BodyPiece + "; level 2 " + meshPiece.source.name + " -> orb ring " + RingPiece);
                MelonLogger.Msg("Re Guard: crafted prefab body renderers=" + bodies.Count + " ring renderers=" + rings.Count + " root behaviours=" + behaviours.Count + " embedded entities=" + clone.Embedded.Count + "; donor recipe=" + donor.name + "; core remains black");
                if (books == 0) MelonLogger.Warning("Re Guard: recipe registered but no book contains donor recipe " + donor.name);
            }
            catch (Exception e)
            {
                try
                {
                    var map = Field(typeof(PrefabManager), "prefabMap").GetValue(null) as Dictionary<uint, NetworkPrefab>;
                    NetworkPrefab current;
                    if (publishedPrefab && map != null && map.TryGetValue(PrefabId, out current) && current != null && current.name == "Crafted Phantom Guard") map.Remove(PrefabId);
                    var items = Table<Item>(); var recipes = Table<GenericCraftingRecipe>();
                    if (publishedItem && items != null && items.Contains(ItemId) && ((Item)items[ItemId]).name == "Crafted Phantom Guard") items.Remove(ItemId);
                    if (publishedRecipe && recipes != null && recipes.Contains(RecipeId) && ((GenericCraftingRecipe)recipes[RecipeId]).name == "Phantom Guard Crafting Recipe") recipes.Remove(RecipeId);
                    var names = Names<Item>(); if (publishedItem && names != null) names.Remove("Crafted Phantom Guard");
                    var recipeNames = Names<GenericCraftingRecipe>(); if (publishedRecipe && recipeNames != null) recipeNames.Remove("Phantom Guard Crafting Recipe");
                    Field(typeof(GenericCraftingRecipe), "mappedResult").SetValue(null, null);
                }
                catch (Exception cleanup) { MelonLogger.Error("Re Guard: crafting cleanup failed: " + cleanup); }
                if (holder != null) UnityEngine.Object.Destroy(holder);
                Done = true; MelonLogger.Error("Re Guard: crafting registration FAILED: " + e);
            }
        }
    }

    internal static class PhantomCore
    {
        private const uint PrefabId = 52420, ItemId = 52421;
        private static GameObject holder;
        internal static NetworkPrefab Template;
        private static bool attempted;

        private static System.Reflection.FieldInfo Field(Type t, string name)
        {
            for (; t != null; t = t.BaseType)
            {
                var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            throw new MissingFieldException(name);
        }

        public static void Register(GameObject guard)
        {
            if (attempted) return;
            attempted = true;
            GameObject made = null;
            Item item = null;
            bool itemAdded = false, nameAdded = false, prefabAdded = false;
            try
            {
                var map = Field(typeof(PrefabManager), "prefabMap").GetValue(null) as Dictionary<uint, NetworkPrefab>;
                if (map == null || map.ContainsKey(PrefabId)) throw new InvalidOperationException("prefab map unavailable or id " + PrefabId + " already used");
                HashedGeneralValue<Item>.CheckItems();
                var items = Field(typeof(HashedGeneralValue<Item>), "items").GetValue(null) as System.Collections.IDictionary;
                var names = Field(typeof(HashedGeneralValue<Item>), "itemsByName").GetValue(null) as System.Collections.IDictionary;
                if (items == null || items.Contains(ItemId) || (names != null && names.Contains("Phantom Core")))
                    throw new InvalidOperationException("item table unavailable or Phantom Core name/id already used");
                NetworkPrefab source = null;
                Pickup sourcePickup = null;
                foreach (var p in map.Values)
                {
                    if (p == null || p.Entity == null) continue;
                    var pickup = p.GetComponent<Pickup>();
                    if (pickup == null || pickup.Item == null) continue;
                    string n = pickup.Item.name;
                    if ((n == "Rock" || n == "Stone" || n == "Small Rock" || n == "Rock Small")
                        && (source == null || p.Hash < source.Hash))
                    { source = p; sourcePickup = pickup; }
                }
                if (source == null) throw new InvalidOperationException("no vanilla Rock/Stone pickup template found");
                MeshFilter orb = null;
                foreach (var r in guard.GetComponentsInChildren<Renderer>(true))
                    if (r != null && r.gameObject.name.Equals("Phantom_orb_LOD0", StringComparison.OrdinalIgnoreCase))
                    { orb = r.GetComponent<MeshFilter>(); break; }
                if (orb == null) throw new InvalidOperationException("Phantom_orb_LOD0 mesh filter not found");
                item = UnityEngine.Object.Instantiate(sourcePickup.Item);
                item.name = "Phantom Core";
                Field(item.GetType(), "hash").SetValue(item, unchecked((int)ItemId));
                Field(item.GetType(), "prefabHash").SetValue(item, PrefabId);
                Field(item.GetType(), "isUsingShrunkenVisual").SetValue(item, false);
                Field(item.GetType(), "isScalingOnGrab").SetValue(item, false);
                UnityEngine.Object.DontDestroyOnLoad(item);
                holder = new GameObject("Re Guard templates"); holder.SetActive(false); UnityEngine.Object.DontDestroyOnLoad(holder);
                NetworkPrefab clone = UnityEngine.Object.Instantiate(source, holder.transform, false);
                made = clone.gameObject;
                clone.name = "Phantom Core";
                Field(typeof(NetworkPrefab), "hash").SetValue(clone, unchecked((int)PrefabId));
                Field(typeof(NetworkPrefab), "canBeSpawnedThroughCommand").SetValue(clone, true);
                Field(typeof(Pickup), "item").SetValue(clone.GetComponent<Pickup>(), item);
                foreach (var lod in clone.GetComponentsInChildren<LODGroup>(true)) if (lod != null) lod.enabled = false;
                foreach (var r in clone.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    r.enabled = false;
                    var filter = r.GetComponent<MeshFilter>();
                    if (filter != null) filter.sharedMesh = null;
                    var skinned = r.GetComponent<SkinnedMeshRenderer>();
                    if (skinned != null) skinned.sharedMesh = null;
                }
                foreach (var c in clone.GetComponentsInChildren<Collider>(true)) if (c != null) c.enabled = false;

                const float radius = 0.09f;
                GameObject visual = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                visual.name = "Phantom Core Orb";
                visual.transform.SetParent(clone.transform, false);
                visual.transform.localPosition = Vector3.zero;
                visual.transform.localRotation = Quaternion.identity;
                visual.transform.localScale = Vector3.one * (radius * 2f);
                var surface = visual.GetComponent<Renderer>();
                surface.sharedMaterial = orb.GetComponent<Renderer>().sharedMaterial;
                var collider = visual.GetComponent<SphereCollider>();
                if (collider == null) throw new InvalidOperationException("sphere collider not created");
                Pickup corePickup = clone.GetComponent<Pickup>();
                var points = new List<GrabPoint>();
                for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                        for (int z = -1; z <= 1; z++)
                        {
                            int count = Math.Abs(x) + Math.Abs(y) + Math.Abs(z);
                            if (count != 1 && count != 3) continue;
                            var point = new GrabPoint();
                            Vector3 position = new Vector3(x, y, z).normalized * radius;
                            Field(typeof(GrabPoint), "position").SetValue(point, position);
                            Field(typeof(GrabPoint), "rotationMode").SetValue(point, RotationMode.Free);
                            Field(typeof(GrabPoint), "isIgnoringAngle").SetValue(point, true);
                            points.Add(point);
                        }
                Field(typeof(Pickup), "grabPointsScale").SetValue(corePickup, 1f);
                Field(typeof(Pickup), "grabPoints").SetValue(corePickup, points.ToArray());
                Field(typeof(Pickup), "childrenColliders").SetValue(corePickup, new Collider[] { collider });
                var crafting = clone.GetComponent<GenericCraftingComponent>();
                if (crafting == null)
                {
                    crafting = clone.gameObject.AddComponent<GenericCraftingComponent>();
                    var ce = clone.Entity;
                    Field(typeof(GenericCraftingComponent), "entity").SetValue(crafting, ce);
                    Field(typeof(GenericCraftingComponent), "pickup").SetValue(crafting, corePickup);
                    Field(typeof(GenericCraftingComponent), "cachedTransform").SetValue(crafting, clone.transform);
                    var coreMaterial = HashedGeneralValue<PhysicalMaterial>.Get(1u);
                    if (coreMaterial == null) throw new InvalidOperationException("iron material unavailable for core crafting component");
                    Field(typeof(GenericCraftingComponent), "material").SetValue(crafting, coreMaterial);
                    Field(typeof(GenericCraftingComponent), "affectedByBehaviours").SetValue(crafting, new MonoBehaviour[0]);
                    Field(typeof(GenericCraftingComponent), "affectedBy").SetValue(crafting, new IAffectCrafting[0]);
                    Field(typeof(GenericCraftingComponent), "onAddedToProjectEffect").SetValue(crafting, new TransformEvent());
                    var b = Field(typeof(NetworkEntity), "networkEntityBehaviours");
                    var behaviours = new List<MonoBehaviour>((MonoBehaviour[])b.GetValue(ce) ?? new MonoBehaviour[0]);
                    behaviours.Add(crafting); b.SetValue(ce, behaviours.ToArray()); Field(typeof(NetworkEntity), "hasNetworkBehaviours").SetValue(ce, true);
                }
                MelonLogger.Msg("Re Guard: Phantom Core uses one orb, sphere collider radius " + radius + " and " + points.Count + " surface grab points; crafting component=" + (crafting != null));
                items[ItemId] = item; itemAdded = true;
                if (names != null) { names[item.name] = item; nameAdded = true; }
                map[PrefabId] = clone; prefabAdded = true;
                Template = clone;
                MelonLogger.Msg("Re Guard: registered Phantom Core prefab " + PrefabId + ", item " + ItemId + " from " + source.name + " (prefab " + source.Hash + "); available via phantom drops and command");
            }
            catch (Exception e)
            {
                try
                {
                    var map = Field(typeof(PrefabManager), "prefabMap").GetValue(null) as Dictionary<uint, NetworkPrefab>;
                    var items = Field(typeof(HashedGeneralValue<Item>), "items").GetValue(null) as System.Collections.IDictionary;
                    var names = Field(typeof(HashedGeneralValue<Item>), "itemsByName").GetValue(null) as System.Collections.IDictionary;
                    if (prefabAdded && map != null) map.Remove(PrefabId);
                    if (itemAdded && items != null) items.Remove(ItemId);
                    if (nameAdded && names != null) names.Remove("Phantom Core");
                }
                catch (Exception cleanup) { MelonLogger.Warning("Re Guard: core cleanup failed: " + cleanup.Message); }
                if (made != null) UnityEngine.Object.Destroy(made);
                if (item != null) UnityEngine.Object.Destroy(item);
                MelonLogger.Error("Re Guard: Phantom Core registration failed: " + e);
            }
        }
    }


    internal static class PhantomDrops
    {
        private static readonly FieldInfo SpawnerPrefab = AccessTools.Field(typeof(Spawner), "prefab");
        private static readonly FieldInfo SpawnerDistribution = AccessTools.Field(typeof(Spawner), "distribution");
        private static bool _canSuppress;

        internal static void Install()
        {
            try
            {
                var kill = AccessTools.DeclaredMethod(typeof(Phantom), "Killed", new Type[] { typeof(HealthObject) });
                var spawn = AccessTools.DeclaredMethod(typeof(SpawnerBase), "Spawn", new Type[] { typeof(NetworkPrefab), typeof(int) });
                if (kill == null) throw new MissingMethodException("Phantom.Killed(HealthObject)");
                var harmony = new HarmonyLib.Harmony("reguard.phantom.loot");
                harmony.Patch(kill, prefix: new HarmonyMethod(typeof(PhantomDrops), "BeforeKilled"));
                if (spawn != null)
                {
                    harmony.Patch(spawn, prefix: new HarmonyMethod(typeof(PhantomDrops), "BeforeSpawner"));
                    _canSuppress = true;
                }
                MelonLogger.Msg("Re Guard: phantom kill hook installed; selected phantom guard-drop suppression=" + _canSuppress + "; core chance 1/100 per real kill");
            }
            catch (Exception e) { MelonLogger.Error("Re Guard: phantom loot hooks failed: " + e); }
        }

        private static bool IsServer() { return NetworkSceneManager.IsServer; }

        private static void BeforeKilled(Phantom __instance, HealthObject healthobject)
        {
            if (!IsServer() || __instance == null || healthobject == null || !__instance.IsAlive) return;
            try
            {
                foreach (Spawner spawner in __instance.GetComponentsInChildren<Spawner>(true))
                {
                    if (spawner == null) continue;
                    var direct = SpawnerPrefab == null ? null : SpawnerPrefab.GetValue(spawner) as NetworkPrefab;
                    var dist = SpawnerDistribution == null ? null : SpawnerDistribution.GetValue(spawner) as UnityEngine.Object;
                    MelonLogger.Msg("Re Guard: phantom loot spawner '" + spawner.name + "' direct="
                        + (direct != null ? direct.name + "/" + direct.Hash : "none") + " distribution=" + (dist != null ? dist.name : "none"));
                    if (dist != null && direct == null)
                        MelonLogger.Msg("Re Guard: distribution selection will be checked for Phantom Guard before spawning");
                }
                int roll = UnityEngine.Random.Range(1, 101);
                if (roll != 1)
                {
                    MelonLogger.Msg("Re Guard: phantom killed; core roll=" + roll + "/100, chance=1/100 (1%); no core dropped");
                    return;
                }
                if (PhantomCore.Template == null)
                {
                    MelonLogger.Error("Re Guard: phantom killed; core roll=1/100 (success), but the core prefab is not registered, so no core was spawned");
                    return;
                }
                Vector3 position = __instance.transform.position;
                NetworkEntity entity = SpawnHelper.Spawn(PhantomCore.Template, SpawnData.Default,
                    LocationChunkHelper.GetBestContaining(position), position, Quaternion.identity);
                if (entity == null)
                    MelonLogger.Error("Re Guard: phantom killed; core roll=1/100 (success), but spawn returned no entity");
                else
                    MelonLogger.Msg("Re Guard: phantom killed; core roll=1/100 (1%), core dropped, entity=" + entity.Identifier);
            }
            catch (Exception e) { MelonLogger.Error("Re Guard: phantom kill/drop handling failed: " + e); }
        }

        private static bool BeforeSpawner(SpawnerBase __instance, NetworkPrefab __0, int __1)
        {
            if (!IsServer() || __instance == null || __0 == null) return true;
            try
            {
                if (__instance.GetComponentInParent<Phantom>() == null) return true;
                if (__0.Hash != GuardLocator.NetworkId)
                {
                    MelonLogger.Msg("Re Guard: phantom loot selected " + __0.name + "/" + __0.Hash + " count=" + __1 + "; allowed");
                    return true;
                }
                MelonLogger.Msg("Re Guard: suppressed phantom's selected Phantom Guard drop (6940), count=" + __1);
                return false;
            }
            catch (Exception e) { MelonLogger.Error("Re Guard: guard drop check failed: " + e); return true; }
        }
    }

    [Module("phantomcore", "Phantom Core commands")]
    public static class PhantomCoreCommands
    {
        [Command("spawn", "Spawn a Phantom Core in front of a player: phantomcore spawn <player>")]
        public static string Spawn(string player)
        {
            if (PhantomCore.Template == null) return "Phantom Core is not registered; check the Re Guard log";
            foreach (Alta.Networking.Scripts.Player.IPlayer ip in Player.AllPlayers)
            {
                Player p = ip as Player;
                if (p == null || p.UserInfo == null || p.PlayerController == null || p.PlayerController.Head == null) continue;
                if (!string.Equals(p.UserInfo.Username, player, StringComparison.OrdinalIgnoreCase)) continue;
                Transform head = p.PlayerController.Head;
                Vector3 forward = head.forward; forward.y = 0f;
                if (forward.sqrMagnitude < 0.01f) forward = Vector3.forward;
                Vector3 pos = head.position + forward.normalized * 0.8f + Vector3.down * 0.4f;
                NetworkEntity entity = SpawnHelper.Spawn(PhantomCore.Template, SpawnData.Default,
                    LocationChunkHelper.GetBestContaining(pos), pos, Quaternion.identity);
                return entity == null ? "Phantom Core spawn failed" : "Spawned Phantom Core (id " + entity.Identifier + ")";
            }
            return "No player named '" + player + "'";
        }
    }

}
