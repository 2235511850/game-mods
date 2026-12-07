using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace RvCraftBridge
{
    [BepInPlugin("yire.rvcraftbridge", "RV Craft Bridge", "1.5.0")]
    public class BridgePlugin : BasePlugin
    {
        internal static ManualLogSource L;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> CraftEnabled;
        internal static ConfigEntry<bool> BuildEnabled;
        internal static ConfigEntry<bool> GunModifyEnabled;
        internal static ConfigEntry<bool> AllFloors;
        internal static ConfigEntry<bool> SkipEmpty;
        internal static ConfigEntry<bool> Verbose;

        public override void Load()
        {
            L = Log;

            Enabled = Config.Bind("General", "Enabled", true,
                "总开关。关闭后本 mod 完全不做任何注入。");
            CraftEnabled = Config.Bind("General", "CraftEnabled", true,
                "制作取材时把房车主题柜算作附近容器。");
            BuildEnabled = Config.Bind("General", "BuildEnabled", true,
                "建造 / 修理取材时把房车主题柜算作附近容器。");
            GunModifyEnabled = Config.Bind("General", "GunModifyEnabled", true,
                "枪械改装时，把房车柜里兼容的部件列进候选，装上后从柜里扣除。");
            AllFloors = Config.Bind("General", "AllFloors", true,
                "true = 房车所有楼层的柜子都能取材；false = 只算当前活动楼层。");
            SkipEmpty = Config.Bind("General", "SkipEmptyCabinets", true,
                "跳过空柜子，减少刷新开销。");
            Verbose = Config.Bind("Advanced", "Verbose", false,
                "打印每次注入明细（排查用）。");

            var h = new Harmony("yire.rvcraftbridge");
            Patch(h, typeof(CraftPatch), "制作 AppendNearbyInventories");
            Patch(h, typeof(UsableInventoriesPatch), "通用 CollectUsableInventoriesAroundPlayer");
            Patch(h, typeof(CollectWithInventoriesPatch), "通用 CollectWithInventories");
            Patch(h, typeof(ExternalSourcesPatch), "物品 CollectExternalItemSourceInventories(bool)");
            Patch(h, typeof(ExternalSourcesNoArgPatch), "物品 CollectExternalItemSourceInventories()");
            Patch(h, typeof(CountMaterialPatch), "计数 CountMaterialFromSources");
            Patch(h, typeof(ConsumeMaterialPatch), "扣料 ConsumeMaterialFromSources");
            Patch(h, typeof(GetCandidatesPatch), "改装 GetCandidates（追加候选）");
            Patch(h, typeof(ChangeGunPartPatch), "改装 ChangeGunPart（扣件·主路径）");
            Patch(h, typeof(InstallCandidatePatch), "改装 InstallCandidate（扣件·备用）");
            Patch(h, typeof(WeaponModifyOpenPatch), "改装 OpenPanel（诊断）");
            Patch(h, typeof(ConsumeOnePatch), "扣件 TryConsumeOneFromInventory（诊断）");

            L.LogInfo("[BRIDGE] v1.5.0 loaded — 制作/建造/改装取材桥已挂载");
        }

        private static void Patch(Harmony h, Type t, string label)
        {
            try
            {
                h.PatchAll(t);
                L.LogInfo("[BRIDGE] 挂钩 OK: " + label);
            }
            catch (Exception e)
            {
                L.LogWarning("[BRIDGE] 挂钩失败: " + label + " -> " + e.GetType().Name + ": " + e.Message);
            }
        }
    }

    // ===================== 挂钩点 =====================

    /// <summary>制作面板：追加附近库存列表。</summary>
    [HarmonyPatch(typeof(CraftPanel), "AppendNearbyInventories")]
    internal static class CraftPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(Il2CppSystem.Collections.Generic.List<InventoryData> inventorys)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.CraftEnabled.Value) return;
            Injector.Inject(inventorys, "CRAFT");
        }
    }

    /// <summary>通用：玩家周围可用容器（建造、修理等路径很可能走这里）。</summary>
    [HarmonyPatch(typeof(NearbyStorageLocator), "CollectUsableInventoriesAroundPlayer")]
    internal static class UsableInventoriesPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(Il2CppSystem.Collections.Generic.List<InventoryData> m_inventories)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.BuildEnabled.Value) return;
            Injector.Inject(m_inventories, "USABLE");
        }
    }

    /// <summary>通用：按坐标/半径扫描附近容器（制作台路径）。</summary>
    [HarmonyPatch(typeof(NearbyStorageLocator), "CollectWithInventories")]
    internal static class CollectWithInventoriesPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(Il2CppSystem.Collections.Generic.List<InventoryData> m_inventories)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.BuildEnabled.Value) return;
            Injector.Inject(m_inventories, "COLLECTW");
        }
    }

    /// <summary>枪械改装：候选部件列表。把房车柜里兼容该槽位的部件追加进去。</summary>
    [HarmonyPatch(typeof(WeaponModifyPanel), "GetCandidates")]
    internal static class GetCandidatesPatch
    {
        private static int _n;

        [HarmonyPostfix]
        internal static void Postfix(Il2CppSystem.Collections.Generic.List<ItemData> __result, GunPartType t)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.GunModifyEnabled.Value) return;
            if (__result == null) return;
            try
            {
                int before = __result.Count;

                var panel = WeaponModifyPanel.instance;
                if (panel == null) { Diag(t, before, 0, "面板实例为空"); return; }
                var weapon = panel.weaponData;
                if (weapon == null) { Diag(t, before, 0, "weaponData 为空"); return; }

                var im = ItemManager.instance;
                if (im == null) { Diag(t, before, 0, "ItemManager 为空"); return; }
                var wattr = im.GetItemAttrById(weapon.itemId)?.TryCast<ItemAttr_RangedWeapon>();
                if (wattr == null) { Diag(t, before, 0, "武器属性不是枪械"); return; }
                if (!wattr.IsSlotModifiable(t)) { Diag(t, before, 0, "该槽位不可改装"); return; }

                // 游戏自己的兼容性筛选表，不自己造规则
                var allowed = im.GetAvailableGunParts(t, wattr);
                if (allowed == null || allowed.Count == 0) { Diag(t, before, 0, "兼容部件表为空"); return; }

                var ids = new HashSet<int>();
                for (int i = 0; i < allowed.Count; i++)
                {
                    var a = allowed[i];
                    if (a != null) ids.Add(a.itemId);
                }
                if (ids.Count == 0) { Diag(t, before, 0, "兼容部件 id 为空"); return; }

                var cabinets = CabinetCache.Get();
                int added = 0, hit = 0;
                foreach (var inv in cabinets)
                {
                    if (inv == null) continue;
                    var list = inv.itemList;
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var it = list[i];
                        if (it == null) continue;
                        if (!ids.Contains(it.itemId)) continue;
                        hit++;
                        if (HasItem(__result, it)) continue;
                        __result.Add(it);
                        added++;
                    }
                }

                Diag(t, before, added, $"兼容id={ids.Count} 柜内命中={hit} 柜子={cabinets.Count} 候选 {before}->{__result.Count}");
            }
            catch (Exception e)
            {
                BridgePlugin.L.LogWarning("[BRIDGE][GCAND+] 异常 " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void Diag(GunPartType t, int before, int added, string note)
        {
            if (_n >= 15) return;
            _n++;
            BridgePlugin.L.LogInfo($"[BRIDGE][GCAND] 槽位={t} 候选={before} 追加={added} {note}");
        }

        private static bool HasItem(Il2CppSystem.Collections.Generic.List<ItemData> list, ItemData item)
        {
            try
            {
                var p = item.Pointer;
                for (int i = 0; i < list.Count; i++)
                {
                    var cur = list[i];
                    if (cur != null && cur.Pointer == p) return true;
                }
            }
            catch { }
            return false;
        }
    }

    /// <summary>安装部件：确认装上了再从房车柜扣掉，避免零件复制。</summary>
    [HarmonyPatch(typeof(WeaponModifyPanel), "InstallCandidate")]
    internal static class InstallCandidatePatch
    {
        private static int _n;

        [HarmonyPrefix]
        internal static void Prefix(ItemData part)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.GunModifyEnabled.Value) return;
            try
            {
                if (part == null) return;
                if (CabinetCache.FindCabinetOf(part) == null) return;
                BridgePlugin.L.LogInfo($"[BRIDGE][GINST] 点击安装：柜内部件 id={part.itemId}");
            }
            catch { }
        }

        [HarmonyPostfix]
        internal static void Postfix(ItemData part)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.GunModifyEnabled.Value) return;
            try
            {
                if (part == null) return;
                var inv = CabinetCache.FindCabinetOf(part);
                if (inv == null) return;      // 游戏自己已经扣掉了，收工

                var panel = WeaponModifyPanel.instance;
                var weapon = panel == null ? null : panel.weaponData;
                if (weapon == null) return;

                var im = ItemManager.instance;
                if (im == null) return;
                var pattr = im.GetItemAttrById(part.itemId)?.TryCast<ItemAttr_GunPart>();
                if (pattr == null) return;
                var slot = pattr.gunPartType;

                var installed = WeaponModifyPanel.GetInstalledPartData(weapon, slot);
                if (installed == null || installed.itemId != part.itemId)
                {
                    if (_n < 8) { _n++; BridgePlugin.L.LogWarning("[BRIDGE][GINST] 未装到枪上，本次不扣柜内物品"); }
                    return;
                }

                bool ok = false;
                try { ok = inv.RemoveItem(part, true); } catch { }
                if (_n < 8)
                {
                    _n++;
                    BridgePlugin.L.LogInfo($"[BRIDGE][GINST] 已从房车柜扣除部件 id={part.itemId} 结果={ok}");
                }
            }
            catch (Exception e)
            {
                BridgePlugin.L.LogWarning("[BRIDGE][GINST] 异常 " + e.GetType().Name + ": " + e.Message);
            }
        }
    }

    /// <summary>真正的装件落点：ItemAttr_RangedWeapon.ChangeGunPart。</summary>
    /// <remarks>
    /// 实测确认：改装面板候选行点击走闭包回调 _BuildCandidateRow_b__0..5（无参数），
    /// 内部直接调 ChangeGunPart，完全不经过 InstallCandidate()，所以只能挂这里。
    /// 参数：ChangeGunPart(ItemData gunPartData, GunPartType gunPartType, ItemData rangedWeaponData)
    /// </remarks>
    [HarmonyPatch(typeof(ItemAttr_RangedWeapon), "ChangeGunPart")]
    internal static class ChangeGunPartPatch
    {
        private static int _n;

        [HarmonyPrefix]
        internal static void Prefix(ItemData m_gunPartData, out InventoryData __state)
        {
            __state = null;
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.GunModifyEnabled.Value) return;
            try
            {
                if (m_gunPartData == null) return;
                __state = CabinetCache.FindCabinetOf(m_gunPartData);
            }
            catch { }
        }

        [HarmonyPostfix]
        internal static void Postfix(ItemData m_gunPartData, GunPartType m_gunPartType, ItemData m_rangedWeaponData, InventoryData __state)
        {
            if (__state == null || m_gunPartData == null) return;
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.GunModifyEnabled.Value) return;
            try
            {
                // 一、确认真的装到枪上，否则"扣了却没装"就是吞物品
                if (m_rangedWeaponData == null) return;
                var installed = WeaponModifyPanel.GetInstalledPartData(m_rangedWeaponData, m_gunPartType);
                if (installed == null || installed.itemId != m_gunPartData.itemId)
                {
                    if (_n < 8) { _n++; BridgePlugin.L.LogWarning("[BRIDGE][GCHG] 已调用装件但槽位未生效，本次不扣"); }
                    return;
                }

                // 二、游戏自己若已把柜里那份移走，就别再扣一次
                if (CabinetCache.FindCabinetOf(m_gunPartData) == null)
                {
                    if (_n < 8) { _n++; BridgePlugin.L.LogInfo("[BRIDGE][GCHG] 游戏已自行移除柜内部件，跳过"); }
                    return;
                }

                // 三、从房车柜扣掉一份
                bool ok = false;
                try { ok = __state.RemoveItem(m_gunPartData, true); } catch { }
                if (_n < 12)
                {
                    _n++;
                    BridgePlugin.L.LogInfo($"[BRIDGE][GCHG] 从房车柜扣除部件 id={m_gunPartData.itemId} 槽位={m_gunPartType} 结果={ok}");
                }
            }
            catch (Exception e)
            {
                BridgePlugin.L.LogWarning("[BRIDGE][GCHG] 异常 " + e.GetType().Name + ": " + e.Message);
            }
        }
    }

    /// <summary>枪械改装面板打开。</summary>
    [HarmonyPatch(typeof(WeaponModifyPanel), "OpenPanel")]
    internal static class WeaponModifyOpenPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(ItemData m_weaponData)
        {
            if (!BridgePlugin.Enabled.Value) return;
            try
            {
                BridgePlugin.L.LogInfo($"[BRIDGE][WMOD] 打开改装面板 柜子={CabinetCache.Get().Count}");
            }
            catch { }
        }
    }

    /// <summary>扣件：记录是否有从房车柜里取走部件的行为。</summary>
    [HarmonyPatch(typeof(BasicItemUI), "TryConsumeOneFromInventory")]
    internal static class ConsumeOnePatch
    {
        [HarmonyPostfix]
        internal static void Postfix(InventoryData inventoryData, ItemData toolItemData, bool __result)
        {
            if (!BridgePlugin.Enabled.Value || !__result) return;
            try
            {
                if (!CabinetCache.IsCabinetInv(inventoryData)) return;
                BridgePlugin.L.LogInfo("[BRIDGE][CONSUME1] 已从房车柜取走一件物品");
            }
            catch { }
        }
    }

    /// <summary>物品交互：外部取料源（修理、加注、建造工地填料等）。</summary>
    [HarmonyPatch(typeof(BasicItemUI), "CollectExternalItemSourceInventories", new Type[] { typeof(bool) })]
    internal static class ExternalSourcesPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(ref Il2CppSystem.Collections.Generic.List<InventoryData> __result)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.BuildEnabled.Value) return;
            Injector.InjectResult(ref __result, "EXTERNAL");
        }
    }

    [HarmonyPatch(typeof(BasicItemUI), "CollectExternalItemSourceInventories", new Type[0])]
    internal static class ExternalSourcesNoArgPatch
    {
        [HarmonyPostfix]
        internal static void Postfix(ref Il2CppSystem.Collections.Generic.List<InventoryData> __result)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.BuildEnabled.Value) return;
            Injector.InjectResult(ref __result, "EXTERNAL0");
        }
    }

    /// <summary>保底：统计材料时，确保房车柜一定在来源列表里。</summary>
    [HarmonyPatch(typeof(BasicItemUI), "CountMaterialFromSources")]
    internal static class CountMaterialPatch
    {
        [HarmonyPrefix]
        internal static void Prefix(Il2CppSystem.Collections.Generic.List<InventoryData> __1)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.BuildEnabled.Value) return;
            Injector.Inject(__1, "COUNT");
        }
    }

    /// <summary>保底：真正扣料时，同样确保柜子在列表里。</summary>
    [HarmonyPatch(typeof(BasicItemUI), "ConsumeMaterialFromSources")]
    internal static class ConsumeMaterialPatch
    {
        [HarmonyPrefix]
        internal static void Prefix(Il2CppSystem.Collections.Generic.List<InventoryData> __1)
        {
            if (!BridgePlugin.Enabled.Value || !BridgePlugin.BuildEnabled.Value) return;
            Injector.Inject(__1, "CONSUME");
        }
    }

    // ===================== 注入逻辑 =====================

    internal static class Injector
    {
        private static readonly Dictionary<string, int> Calls = new Dictionary<string, int>();
        private static readonly Dictionary<string, int> Added = new Dictionary<string, int>();

        internal static void InjectResult(ref Il2CppSystem.Collections.Generic.List<InventoryData> list, string tag)
        {
            try
            {
                var cabinets = CabinetCache.Get();
                if (cabinets.Count == 0) return;
                if (list == null) list = new Il2CppSystem.Collections.Generic.List<InventoryData>();
                Inject(list, tag);
            }
            catch (Exception e) { Warn(tag, e); }
        }

        internal static void Inject(Il2CppSystem.Collections.Generic.List<InventoryData> list, string tag)
        {
            if (list == null) return;
            try
            {
                var cabinets = CabinetCache.Get();
                if (cabinets.Count == 0) return;

                int before = list.Count;
                int added = 0;
                foreach (var inv in cabinets)
                {
                    if (inv == null) continue;
                    if (Contains(list, inv)) continue;
                    list.Add(inv);
                    added++;
                }

                int n = Bump(Calls, tag);
                Bump(Added, tag, added);
                if (added > 0 && ShouldLog(tag, n))
                    BridgePlugin.L.LogInfo($"[BRIDGE][{tag}] call#{n} 柜子={cabinets.Count} 注入={added} 列表 {before}->{list.Count}");
            }
            catch (Exception e) { Warn(tag, e); }
        }

        private static readonly Dictionary<string, int> Logged = new Dictionary<string, int>();

        /// <summary>每个挂钩只打印前几次，避免每帧刷屏。</summary>
        private static bool ShouldLog(string tag, int callNo)
        {
            int count;
            Logged.TryGetValue(tag, out count);
            int quota = BridgePlugin.Verbose.Value ? 20 : 3;
            if (count >= quota) return false;
            Logged[tag] = count + 1;
            return true;
        }

        private static void Warn(string tag, Exception e)
        {
            if (BridgePlugin.Verbose.Value)
                BridgePlugin.L.LogWarning($"[BRIDGE][{tag}] 注入异常 {e.GetType().Name}: {e.Message}");
        }

        private static int Bump(Dictionary<string, int> d, string k, int by = 1)
        {
            int v;
            d.TryGetValue(k, out v);
            v += by;
            d[k] = v;
            return v;
        }

        internal static string Summary()
        {
            var sb = new StringBuilder();
            foreach (var kv in Calls) sb.Append($"{kv.Key}:{kv.Value}/{Get(Added, kv.Key)} ");
            return sb.ToString().Trim();
        }

        private static int Get(Dictionary<string, int> d, string k)
        {
            int v; d.TryGetValue(k, out v); return v;
        }

        private static bool Contains(Il2CppSystem.Collections.Generic.List<InventoryData> list, InventoryData inv)
        {
            try
            {
                var target = inv.Pointer;
                for (int i = 0; i < list.Count; i++)
                {
                    var cur = list[i];
                    if (cur != null && cur.Pointer == target) return true;
                }
            }
            catch { }
            return false;
        }
    }

    /// <summary>短时间内缓存房车柜子列表，避免每帧反射扫描。</summary>
    internal static class CabinetCache
    {
        private const float Ttl = 0.2f;
        private static float _next;
        private static readonly List<InventoryData> Items = new List<InventoryData>();

        internal static List<InventoryData> Get()
        {
            float now;
            try { now = UnityEngine.Time.realtimeSinceStartup; } catch { now = 0f; }

            if (now > 0f && now < _next) return Items;
            _next = now + Ttl;

            Items.Clear();
            try { RvApi.CollectCabinets(Items); } catch { }
            return Items;
        }

        internal static void Invalidate() { _next = 0f; }

        /// <summary>某个库存对象是不是房车柜。</summary>
        internal static bool IsCabinetInv(InventoryData inv)
        {
            if (inv == null) return false;
            try
            {
                var p = inv.Pointer;
                foreach (var cur in Get()) if (cur != null && cur.Pointer == p) return true;
            }
            catch { }
            return false;
        }

        /// <summary>某个物品当前是否放在房车柜里。</summary>
        internal static bool ItemInCabinet(ItemData item)
        {
            return FindCabinetOf(item) != null;
        }

        /// <summary>找出装着该物品的房车柜，没有则返回 null。</summary>
        internal static InventoryData FindCabinetOf(ItemData item)
        {
            if (item == null) return null;
            try
            {
                var ptr = item.Pointer;
                foreach (var inv in Get())
                {
                    if (inv == null) continue;
                    var list = inv.itemList;
                    if (list == null) continue;
                    for (int i = 0; i < list.Count; i++)
                    {
                        var it = list[i];
                        if (it != null && it.Pointer == ptr) return inv;
                    }
                }
            }
            catch { }
            return null;
        }
    }

    // ===================== 房车 API（反射） =====================

    internal static class RvApi
    {
        private static bool _ready;
        private static Type _baseState, _dedicated, _cabinStorage, _fixtureData;
        private static FieldInfo _fBoundWorld, _fFloors, _fFloorId, _fWallFixtures, _fFixtureId, _fKind;
        private static MethodInfo _mGetManifest, _mContains, _mTryWarehouse, _mStorageSize;
        private static bool _initFailLogged;

        internal static bool Init()
        {
            if (_ready) return true;
            Assembly asm = null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if ((a.GetName().Name ?? "").IndexOf("ZedMobileBase", StringComparison.OrdinalIgnoreCase) >= 0) { asm = a; break; }
            if (asm == null)
            {
                if (!_initFailLogged) { _initFailLogged = true; BridgePlugin.L.LogWarning("[BRIDGE] 房车 API 未加载，本次跳过"); }
                return false;
            }

            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            _baseState = asm.GetType("ZedMobileBase.RvBaseState");
            _dedicated = asm.GetType("ZedMobileBase.RvDedicatedStorage");
            _cabinStorage = asm.GetType("ZedMobileBase.RvCabinStorage");
            _fixtureData = asm.GetType("ZedMobileBase.RvWallFixtureData");
            if (_baseState == null || _dedicated == null || _cabinStorage == null || _fixtureData == null) return false;

            _fBoundWorld = _baseState.GetField("boundWorld", F);
            _mGetManifest = _baseState.GetMethod("GetManifest", F, null, new[] { typeof(GameData) }, null);
            _fFloors = asm.GetType("ZedMobileBase.RvBaseManifest")?.GetField("Floors", F);
            var floorType = asm.GetType("ZedMobileBase.RvFloorData");
            _fFloorId = floorType?.GetField("FloorId", F);
            _fWallFixtures = floorType?.GetField("WallFixtures", F);
            _fFixtureId = _fixtureData.GetField("Id", F);
            _fKind = _fixtureData.GetField("Kind", F);
            _mContains = _dedicated.GetMethod("Contains", F);
            _mStorageSize = _dedicated.GetMethod("StorageSize", F);
            _mTryWarehouse = _cabinStorage.GetMethod("TryWarehouseInventory", F);

            _ready = _fBoundWorld != null && _mGetManifest != null && _fFloors != null
                     && _fFloorId != null && _fWallFixtures != null && _fFixtureId != null
                     && _fKind != null && _mTryWarehouse != null;
            return _ready;
        }

        internal static void CollectCabinets(List<InventoryData> into)
        {
            if (!Init()) return;
            var world = World();
            if (world == null) return;
            var manifest = Manifest(world);
            if (manifest == null) return;

            foreach (var floor in Floors(manifest))
            {
                if (floor == null) continue;
                foreach (var fx in Fixtures(floor))
                {
                    if (fx == null) continue;
                    if (!IsThemedCabinet(fx)) continue;

                    var inv = Storage(world, floor, fx);
                    if (inv == null) continue;
                    if (BridgePlugin.SkipEmpty.Value && CountItems(inv) <= 0) continue;
                    if (AlreadyThere(into, inv)) continue;
                    into.Add(inv);
                }
            }
        }

        private static bool AlreadyThere(List<InventoryData> into, InventoryData inv)
        {
            try
            {
                var p = inv.Pointer;
                foreach (var cur in into) if (cur != null && cur.Pointer == p) return true;
            }
            catch { }
            return false;
        }

        private static GameData World()
        {
            try { return _fBoundWorld?.GetValue(null) as GameData; } catch { return null; }
        }

        private static object Manifest(GameData world)
        {
            try { return _mGetManifest.Invoke(null, new object[] { world }); } catch { return null; }
        }

        private static List<object> Floors(object manifest)
        {
            var outList = new List<object>();
            try
            {
                var list = _fFloors.GetValue(manifest);
                if (list == null) return outList;
                int n = Count(list);
                for (int i = 0; i < n; i++) outList.Add(Item(list, i));
            }
            catch { }
            return outList;
        }

        private static List<object> Fixtures(object floor)
        {
            var outList = new List<object>();
            try
            {
                var list = _fWallFixtures.GetValue(floor);
                if (list == null) return outList;
                int n = Count(list);
                for (int i = 0; i < n; i++) outList.Add(Item(list, i));
            }
            catch { }
            return outList;
        }

        private static object Kind(object fx)
        {
            try { return _fKind.GetValue(fx); } catch { return null; }
        }

        private static readonly HashSet<string> ThemedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MaterialCrate", "ComponentCabinet", "ArmoryCabinet", "AmmoDrawers", "TacticalWardrobe",
            "ToolChest", "PantryRefrigerator", "MedicalCabinet", "SeedHutch", "EnergyLocker",
            "VehiclePartsRack", "UtilitySideboard", "DefenseTransitCase", "PetCareHutch", "SecureVault"
        };

        private static bool IsThemedCabinet(object fx)
        {
            try
            {
                var k = Kind(fx);
                if (k == null) return false;
                if (ThemedKinds.Contains(k.ToString())) return true;
                if (_mStorageSize != null)
                {
                    var size = _mStorageSize.Invoke(null, new[] { k });
                    if (size != null)
                    {
                        var tu = (ValueTuple<int, int>)size;
                        if (tu.Item1 * tu.Item2 >= 2000) return true;
                    }
                }
                return (bool)_mContains.Invoke(null, new[] { k });
            }
            catch { return false; }
        }

        private static InventoryData Storage(object world, object floor, object fx)
        {
            try
            {
                var args = new object[] { world, floor, fx, false, null };
                var ok = (bool)_mTryWarehouse.Invoke(null, args);
                if (!ok) return null;
                return args[4] as InventoryData;
            }
            catch { return null; }
        }

        private static int CountItems(InventoryData inv)
        {
            try
            {
                var items = inv.itemList;
                return items == null ? 0 : items.Count;
            }
            catch { return 0; }
        }

        private static int Count(object il2cppList)
        {
            var m = il2cppList.GetType().GetMethod("get_Count");
            return m == null ? 0 : Convert.ToInt32(m.Invoke(il2cppList, null));
        }

        private static object Item(object il2cppList, int i)
        {
            var m = il2cppList.GetType().GetMethod("get_Item");
            return m == null ? null : m.Invoke(il2cppList, new object[] { i });
        }
    }
}
