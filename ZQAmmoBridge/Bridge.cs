using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace ZQAmmoBridge
{
    [BepInPlugin(Guid, "ZQ Ammo Bridge", "1.0.0")]
    [BepInDependency("zedzone.ammohelper.exp", BepInDependency.DependencyFlags.SoftDependency)]
    public class BridgePlugin : BasePlugin
    {
        public const string Guid = "yire.zqammobridge";

        internal static ManualLogSource L;
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<bool> IncludeClothing;
        internal static ConfigEntry<bool> IncludeOther;
        internal static ConfigEntry<bool> Verbose;

        internal static int LogLeft = 12;
        private static bool _hooked;

        public override void Load()
        {
            L = Log;

            Enabled = Config.Bind("General", "Enabled", true,
                "总开关。关掉后压弹恢复原样，只认主背包 + 套包。");
            IncludeClothing = Config.Bind("General", "IncludeClothing", true,
                "算上穿在身上的服装/防具槽：帽子、面罩、躯干、下身、鞋、披风、头饰，以及躯干/下身的多件列表。");
            IncludeOther = Config.Bind("General", "IncludeOther", true,
                "算上其余装备槽：背包、武器、手持设备、投掷物、特殊装备、外骨骼、推进器、护盾、照明工具。");
            Verbose = Config.Bind("General", "Verbose", false,
                "打印每次追加的容器明细（排查用）。");

            // 加载器大多数时候会按依赖把它排到压弹助手之后；排不到就等程序集出现再挂。
            if (TryHook()) return;

            L.LogInfo("[ZQBRIDGE] 压弹助手尚未加载，等 AmmoHelperExp 出现后再挂");
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        }

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs e)
        {
            try
            {
                if (e.LoadedAssembly.GetName().Name != "AmmoHelperExp") return;
            }
            catch { return; }

            try
            {
                if (TryHook()) AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            }
            catch (Exception ex)
            {
                L.LogWarning("[ZQBRIDGE] 延迟挂载失败: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static bool TryHook()
        {
            if (_hooked) return true;

            try
            {
                var t = AccessTools.TypeByName("AmmoHelperExp.ButtonPatch");
                if (t == null) return false;

                MethodInfo target = null;
                foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (m.Name != "CollectNested") continue;
                    if (m.GetParameters().Length == 3) { target = m; break; }
                }
                if (target == null)
                {
                    L.LogWarning("[ZQBRIDGE] 找不到 CollectNested(InventoryData, List, int) —— 压弹助手可能改版了");
                    return false;
                }

                var post = typeof(CollectNestedPatch).GetMethod(
                    nameof(CollectNestedPatch.Postfix),
                    BindingFlags.Static | BindingFlags.NonPublic);

                new Harmony(Guid).Patch(target, postfix: new HarmonyMethod(post));
                _hooked = true;

                L.LogInfo("[ZQBRIDGE] v1.0.0 loaded — 装备槽容器已接入压弹（" + target.Name + "）");
                WarnIfNestedOff(t);
                return true;
            }
            catch (Exception e)
            {
                L.LogError("[ZQBRIDGE] 挂载失败: " + e);
                return false;
            }
        }

        /// <summary>IncludeNested 关掉时 CollectNested 根本不会被调用，装备槽也就白挂，提前提醒。</summary>
        private static void WarnIfNestedOff(Type buttonPatch)
        {
            try
            {
                var f = buttonPatch.GetField("CfgIncludeNested", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (f == null) return;
                var cfg = f.GetValue(null) as ConfigEntry<bool>;
                if (cfg != null && !cfg.Value)
                {
                    L.LogWarning("[ZQBRIDGE] 压弹助手的 IncludeNested = false，CollectNested 不会被调用，" +
                                 "装备槽不生效。把 BepInEx\\config\\zedzone.ammohelper.exp.cfg 里的 IncludeNested 改成 true。");
                }
            }
            catch { }
        }
    }

    // ===================== 挂钩点 =====================

    /// <summary>
    /// 压弹助手在 Fill() 里先 new List{主背包}，再调 CollectNested(主背包, list, 0)。
    /// 这里补上装备槽的容器：depth==0 只会在顶层走一次，递归层不处理，避免重复。
    /// </summary>
    internal static class CollectNestedPatch
    {
        // 目标签名：CollectNested(InventoryData inv, List<InventoryData> into, int depth)
        // 用 __索引 而不是形参名，避免压弹助手哪天把参数改名。
        internal static void Postfix(InventoryData __0, Il2CppSystem.Collections.Generic.List<InventoryData> __1, int __2)
        {
            if (!BridgePlugin.Enabled.Value) return;
            if (__2 != 0) return;          // 只在顶层补一次，递归层不处理
            if (__1 == null) return;

            try { EquipInjector.Inject(__1); }
            catch (Exception e)
            {
                BridgePlugin.L.LogWarning("[ZQBRIDGE] 追加装备槽异常: " + e.GetType().Name + ": " + e.Message);
            }
        }
    }

    // ===================== 装备槽 → 容器 =====================

    internal static class EquipInjector
    {
        internal static void Inject(Il2CppSystem.Collections.Generic.List<InventoryData> into)
        {
            var gc = GameController.instance;
            var ch = gc == null ? null : gc.playerCharacter;
            var cd = ch == null ? null : ch.characterData;
            var eq = cd == null ? null : cd.characterEquipmentData;
            if (eq == null) return;

            var seen = new HashSet<IntPtr>();
            for (int i = 0; i < into.Count; i++)
            {
                var v = into[i];
                if (v != null) seen.Add(v.Pointer);
            }

            int before = into.Count;
            int added = 0;
            var detail = new StringBuilder();

            if (BridgePlugin.IncludeClothing.Value)
            {
                Add(eq.hatItemData, into, seen, "帽", detail, ref added);
                Add(eq.faceMaskItemData, into, seen, "面罩", detail, ref added);
                Add(eq.torseItemData, into, seen, "躯干", detail, ref added);
                Add(eq.legItemData, into, seen, "下身", detail, ref added);
                Add(eq.feetItemData, into, seen, "鞋", detail, ref added);
                Add(eq.cloakItemData, into, seen, "披风", detail, ref added);
                Add(eq.headDecorationItemData, into, seen, "头饰", detail, ref added);
                AddList(eq.torseItemList, into, seen, "躯干列", detail, ref added);
                AddList(eq.legItemList, into, seen, "下身列", detail, ref added);
            }

            if (BridgePlugin.IncludeOther.Value)
            {
                Add(eq.backpackItemData, into, seen, "背包", detail, ref added);
                Add(eq.throwableItemData, into, seen, "投掷", detail, ref added);
                Add(eq.specialEquipmentItemData, into, seen, "特殊", detail, ref added);
                Add(eq.exoskeletonItemData, into, seen, "外骨骼", detail, ref added);
                Add(eq.thrusterItemData, into, seen, "推进", detail, ref added);
                Add(eq.shieldItemData, into, seen, "护盾", detail, ref added);
                Add(eq.lightingToolItemData, into, seen, "照明", detail, ref added);
                Add(eq.currentWeaponItemData, into, seen, "当前武器", detail, ref added);
                AddArray(eq.weaponItemDataAry, into, seen, "武器位", detail, ref added);
                AddArray(eq.handheldDeviceItemDataAry, into, seen, "手持", detail, ref added);
            }

            if (added == 0)
            {
                if (BridgePlugin.Verbose.Value && BridgePlugin.LogLeft > 0)
                {
                    BridgePlugin.LogLeft--;
                    BridgePlugin.L.LogInfo("[ZQBRIDGE] 装备槽无可用容器（追加 0），列表仍为 " + into.Count);
                }
                return;
            }

            if (BridgePlugin.Verbose.Value || BridgePlugin.LogLeft > 0)
            {
                if (!BridgePlugin.Verbose.Value) BridgePlugin.LogLeft--;
                BridgePlugin.L.LogInfo("[ZQBRIDGE] 装备槽追加容器 " + added + " 个（列表 " + before + " -> " + into.Count + "）：" + detail);
            }
        }

        private static void Add(ItemData it, Il2CppSystem.Collections.Generic.List<InventoryData> into,
                                HashSet<IntPtr> seen, string slot, StringBuilder detail, ref int added)
        {
            if (it == null) return;

            InventoryData inv;
            try { inv = it.inventoryData; }
            catch { return; }
            if (inv == null) return;

            IntPtr p;
            try { p = inv.Pointer; }
            catch { return; }
            if (!seen.Add(p)) return;

            into.Add(inv);
            added++;
            detail.Append(' ').Append(slot);
            try { detail.Append('[').Append(inv.itemList.Count).Append(']'); } catch { }
        }

        private static void AddList(Il2CppSystem.Collections.Generic.List<ItemData> list,
                                    Il2CppSystem.Collections.Generic.List<InventoryData> into,
                                    HashSet<IntPtr> seen, string slot, StringBuilder detail, ref int added)
        {
            if (list == null) return;
            int n;
            try { n = list.Count; } catch { return; }
            for (int i = 0; i < n; i++)
            {
                ItemData it;
                try { it = list[i]; } catch { continue; }
                Add(it, into, seen, slot + i, detail, ref added);
            }
        }

        private static void AddArray(Il2CppReferenceArray<ItemData> arr,
                                     Il2CppSystem.Collections.Generic.List<InventoryData> into,
                                     HashSet<IntPtr> seen, string slot, StringBuilder detail, ref int added)
        {
            if (arr == null) return;
            int n;
            try { n = arr.Length; } catch { return; }
            for (int i = 0; i < n; i++)
            {
                ItemData it;
                try { it = arr[i]; } catch { continue; }
                Add(it, into, seen, slot + i, detail, ref added);
            }
        }
    }
}
