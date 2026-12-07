# ZQ Ammo Bridge — 让压弹助手认身上的装备

把**穿在身上的装备**接进压弹助手的容器列表，让服装口袋里的弹匣和子弹也能被压。

- 插件 GUID：`yire.zqammobridge`
- 当前版本：`1.0.0`
- 类型：Harmony 运行时补丁（不动游戏文件，不动压弹助手文件）

---

## 一、解决的问题

压弹助手（Zedtool-压弹助手 v1.5.14）的容器范围是**玩家背包树**：

```csharp
InventoryData val = PlayerInventory();          // characterData.inventoryData
List<InventoryData> list = new List<InventoryData> { val };
if (includeNested) CollectNested(val, list, 0);  // 只认 itemList 里带 inventoryData 的物品
```

也就是说它只看得见**装在背包格子里的东西**。而服装走的是另一套数据——`CharacterData.characterEquipmentData`，和背包完全平行：

```
hatItemData / faceMaskItemData / torseItemData / legItemData / feetItemData
cloakItemData / backpackItemData / weaponItemDataAry / handheldDeviceItemDataAry
torseItemList / legItemList / specialEquipmentItemData / lightingToolItemData ...
```

「多口袋休闲裤」就是 `legItemData`（下身槽），它的口袋是这条裤子 `ItemData.inventoryData` 上的容器。压弹助手从头到尾没碰过 `characterEquipmentData`，所以弹匣躺在裤袋里就一个都扫不到，日志表现为：

```
[ZQ] 压弹完成：0 个弹匣 / 0 发
```

本 mod 把装备槽上所有带容器的 `ItemData` 追加进那个 list。

---

## 二、依赖

| 组件 | 版本 / ID | 作用 |
|---|---|---|
| ZED ZONE 代码模组加载器 | 工坊 `3834614258`（BepInEx 6 IL2CPP） | 前置 |
| Zedtool - Better Game Experience | **v1.9.11**（工坊 `3835627598`） | 提供 `AmmoHelperExp`（压弹助手 v1.5.14） |

压弹助手的 `IncludeNested` 必须为 `true`（默认就是）。设成 `false` 时它根本不会调用 `CollectNested`，本 mod 挂载点不会被执行——启动时会往日志里写一条警告。

---

## 三、安装 / 卸载

**装**：`ZQAmmoBridge.dll` + `mod.json` 放进

```
<游戏目录>\Mods\ZQAmmoBridge\
```

**卸**：删掉整个 `Mods\ZQAmmoBridge\` 目录。压弹立即恢复原样，没有残留。

---

## 四、挂载点

只有一个，因为压弹助手的容器列表就在这一处成形：

| 目标 | 方法 | 时机 |
|---|---|---|
| `AmmoHelperExp.ButtonPatch` | `CollectNested(InventoryData, List<InventoryData>, int)` | Postfix，`depth == 0` 时追加 |

`Fill()` 的调用链是：

```
Fill(bool includeNested)
 └─ list = new List { 主背包 }
 └─ CollectNested(主背包, list, 0)     ← 在这里追加装备槽
 └─ 扫弹匣 / 扫弹药 / 跨容器取弹 / 写回装填数 / DeductAmmo 扣料   ← 原样跑，一行没改
```

`CollectNested` 内部会递归调用自己（套包里还有套包），所以 Postfix 里用 `depth == 0` 做闸门，只在顶层补一次，递归层不处理。

**为什么只追加容器就够了**：`Fill` 后面扫弹匣、跨容器取弹、`DeductAmmo` 扣弹全部按 `list` 里的容器走。容器进去了，剩下全是现成的。本 mod 不改任何判定、不碰 `properties` 写回。

---

## 五、配置

`BepInEx\config\yire.zqammobridge.cfg`

| 键 | 默认 | 说明 |
|---|---|---|
| `[General] Enabled` | true | 总开关，关掉后压弹恢复原样 |
| `[General] IncludeClothing` | true | 服装/防具槽：帽子、面罩、躯干、下身、鞋、披风、头饰，以及 `torseItemList` / `legItemList` 多件列表 |
| `[General] IncludeOther` | true | 其余槽：背包、武器位、手持设备、投掷、特殊装备、外骨骼、推进器、护盾、照明 |
| `[General] Verbose` | false | 每次追加都打明细（默认只打前 12 次） |

---

## 六、日志速查

插件会在 `BepInEx\LogOutput.log` 里写：

```
[ZQBRIDGE] v1.0.0 loaded — 装备槽容器已接入压弹（CollectNested）
[ZQBRIDGE] 装备槽追加容器 2 个（列表 1 -> 3）： 下身[5] 背包[24]
[AMMOEXP] ===== 一键压弹 =====
[AMMOEXP]   容器数=3
[AMMOEXP]   跨容器取弹：弹匣在容器#1，从容器#0 取 30 发
[AMMOEXP] 结果：弹匣 3 个；补满 2 个，共 60 发
```

`容器数=1` 说明没追加成功；正常应该比之前大。

---

## 七、失效排查

1. 日志里没有 `[ZQBRIDGE]` → DLL 没加载。看 `Mods\ZQAmmoBridge\` 里有没有 dll + mod.json，`enabled` 是不是 true。
2. `找不到 AmmoHelperExp.ButtonPatch` → 压弹助手没装，或加载顺序不对。本插件对它是**软依赖**，正常会自动排到它后面；如果还失败，把 `AmmoHelperExp.dll` 确认在工坊 `3835627598` 下。
3. `找不到 CollectNested` → 压弹助手改版了（签名从 3 个参数变了），需要重新 dump。
4. `IncludeNested = false` 的警告 → 改 `zedzone.ammohelper.exp.cfg` 里的 `IncludeNested`。
5. 追加成功但压弹还是 0 → 那件衣服可能没口袋（`ItemData.inventoryData` 为空），或者弹匣是「已满」状态被跳过。

---

## 八、已知限制

- **不支持附近容器/地上物品**。压弹助手只处理玩家身上的东西，接外部容器是另一个量级的事（涉及容器生命周期、多人同步），本 mod 不做。
- 依赖压弹助手的私有方法名 `CollectNested`。它一改签名就失效，排查见上一节第 3 条。
- 只单机。联机时装备槽由主机同步，容器注入可能不同步。
- 不发布创意工坊：依赖别的 mod 的私有实现，对方更新就会碎。

---

## 九、版本历史

| 版本 | 内容 |
|---|---|
| 1.0.0 | 装备槽容器接入压弹；`IncludeClothing` / `IncludeOther` 分组开关 |
