# RV Craft Bridge — 房车主题柜取材桥

让**末日房车（ZedMobileBase）的 20×100 主题柜**参与原版取材，等价于把柜子当成"身边的大箱子"。

自制本地 mod，未发布创意工坊。只在下面这套确切版本上验证过。

- 插件 GUID：`yire.rvcraftbridge`
- 当前版本：`1.5.0`
- 类型：Harmony 运行时补丁（不改游戏文件，不改其他 mod 文件）

---

## 一、解决的问题

房车 mod 的 15 个主题柜（每柜 20×100 = 2000 格）**没有挂原版 `Inventory` 组件**，内容存在自建的 `RvDedicatedStorage` / `RvCabinStorage` 里。后果：

- 制作台取材时看不到柜子（原版 + Zedtool 的 `NearbyStorageLocator` 只扫 `isContainer=True` 的原版容器）
- 建造、修理同理
- 枪械改装面板的候选列表只扫背包和套包

原来只能靠"在车厢里额外塞几个原版箱子"凑合，但原版箱子容量小、没分类，替代不了主题柜。

本 mod 把柜子的 `InventoryData` 接到原版取材链路上。

---

## 二、依赖（版本必须对得上）

| 组件 | 版本 / ID | 作用 |
|---|---|---|
| ZED ZONE 代码模组加载器 | 工坊 `3834614258`（BepInEx 6 IL2CPP） | 前置，提供 `ZED MODS` 加载 |
| 末日房车 ZedMobileBase | **v2.4.1** | 提供主题柜与 `RvCabinStorage` 等类型 |
| Zedtool - Better Game Experience | **v1.9.11**（工坊 `3835627598`） | 提供 `NestedInventory` 取材链路与 `NearbyStorageLocator` |

> 房车版本是本 mod 最脆弱的一环。它靠反射访问房车 `internal` 类型，房车一重构就可能失效。

游戏路径：`C:\app\Steam\steamapps\common\ZED ZONE`

---

## 三、安装 / 卸载

**装**：把 `RvCraftBridge.dll`（+ `mod.json`）放进

```
ZED ZONE\Mods\RvCraftBridge\
```

从 **Steam 启动**游戏（别直接双击 exe）。主菜单左上 `ZED MODS` 计数 +1 即加载成功。

**卸**：直接删掉 `Mods\RvCraftBridge` 整个文件夹。零残留，不动任何存档数据。

**源码**：`C:\Users\Yire\WorkBuddy\2026-12-07-11-09-09\zedprobe\RvCraftBridge\`
重新编译：`dotnet build -c Release`，产物直接输出到上面那个 Mods 目录。

---

## 四、功能

| 场景 | 行为 |
|---|---|
| 制作 | 房车所有楼层的主题柜进入附近容器列表，材料可直接取用 |
| 建造 / 修理 | 同上，建造菜单材料统计、工地填料、锤子修理都能读到柜子 |
| 枪械改装 | 柜里兼容当前槽位的部件出现在候选列表；**装上后从柜里扣一份** |

取材半径仍由 Zedtool 的 `NearbyRadius` 控制（原版容器那部分），主题柜不受半径限制（只要柜子被读到）。

---

## 五、原理（重点，修改前必读）

### 5.1 为什么改配置没用

Zedtool 悬停诊断显示柜子是 `TerrainObject kind=1 isContainer=False hasInv=False`。

`NearbyStorageLocator.Collect` / `CollectContainers` 只认 `isContainer=True` 的原版容器，所以 `NearbyRadius` 调到多少都扫不到。房车 mod 也没有"把柜子暴露成原版容器"的开关。**只能从代码层接。**

### 5.2 房车柜的类型链路（反射用）

```
RvBaseState.boundWorld                      → GameData
RvBaseState.GetManifest(world)              → RvBaseManifest
manifest.Floors                             → RvFloorData[]
floor.WallFixtures                          → RvWallFixtureData[] { Id, Kind }
RvDedicatedStorage.StorageSize(kind)        → 尺寸（主题柜 = 20×100 = 2000）
RvCabinStorage.TryWarehouseInventory(world, floor, fixture, false, out InventoryData)
```

**判定"是不是主题柜"只能靠枚举名硬匹配**，不能用 `RvDedicatedStorage.Contains(kind)` —— 后者实测恒为 `false`（内部是 `First..Last` 区间判断，运行时未初始化）。

15 个储物 Kind 枚举名：

```
MaterialCrate / ComponentCabinet / ArmoryCabinet / AmmoDrawers / TacticalWardrobe
ToolChest / PantryRefrigerator / MedicalCabinet / SeedHutch / EnergyLocker
VehiclePartsRack / UtilitySideboard / DefenseTransitCase / PetCareHutch / SecureVault
```

判定走三重兜底：枚举名匹配 → `StorageSize >= 2000` → 最后才 `Contains`。

### 5.3 挂接点

| 目标方法 | 类型 | 用途 |
|---|---|---|
| `CraftPanel.AppendNearbyInventories` | postfix | 制作取材，追加柜子 `InventoryData` |
| `NearbyStorageLocator.CollectUsableInventoriesAroundPlayer` | postfix | 周边可用容器（建造/修理主路径） |
| `NearbyStorageLocator.CollectWithInventories` | postfix | 制作台按坐标扫描路径 |
| `BasicItemUI.CollectExternalItemSourceInventories(bool)` | postfix | 物品交互取料源 |
| `BasicItemUI.CollectExternalItemSourceInventories()` | postfix | 同上，无参重载 |
| `BasicItemUI.CountMaterialFromSources` | **prefix** | 统计材料兜底追加 |
| `BasicItemUI.ConsumeMaterialFromSources` | **prefix** | 扣料兜底追加 |
| `WeaponModifyPanel.GetCandidates` | postfix | 改装候选追加柜内部件 |
| `ItemAttr_RangedWeapon.ChangeGunPart` | prefix + postfix | **真正的装件落点，扣件在此** |
| `WeaponModifyPanel.InstallCandidate` | prefix + postfix | 备用扣件路径（正常路径不会走到） |

每个挂钩独立 try/catch，一个签名对不上不影响其他，日志会打 `挂钩 OK:` 或 `挂钩失败:`。

### 5.4 改装为什么必须挂 `ChangeGunPart`

这是踩过的坑，别再走一遍：

改装面板候选行的点击走**编译器生成的闭包回调** `__c__DisplayClass135_0._BuildCandidateRow_b__0..5`（无参数，捕获 `rowData` + `__4__this`），内部**直接调 `ChangeGunPart`，完全不经过 `InstallCandidate()`**。

所以第一版挂 `InstallCandidate` 时日志 `GINST` 一条都没有 —— 挂上了，但那是条死路。表现就是"配件装上了，柜里没少"，即道具复制。

`ChangeGunPart` 是所有装件动作的唯一落点，签名：

```csharp
ItemAttr_RangedWeapon.ChangeGunPart(ItemData gunPartData, GunPartType gunPartType, ItemData rangedWeaponData)
GunPartType: Barrel=0 / Aimer=1 / Gunstock=2 / ShellCollector=3
```

扣件三步，顺序不能反（防吞物品 / 防重复扣）：

1. **Prefix** 用 `out InventoryData __state` 记下部件所在柜
2. **Postfix** 先用 `WeaponModifyPanel.GetInstalledPartData(weapon, slot)` 确认槽位**真的**换成了这个部件，没生效就不扣
3. 再确认柜里那份**还在**，才 `__state.RemoveItem(part, true)` 扣一份

---

## 六、配置

`BepInEx\config\yire.rvcraftbridge.cfg`（首次启动生成，改完存盘无需重启）

| 键 | 默认 | 说明 |
|---|---|---|
| `Enabled` | true | 总开关 |
| `CraftEnabled` | true | 制作取材 |
| `BuildEnabled` | true | 建造 / 修理取材 |
| `GunModifyEnabled` | true | 枪械改装候选 + 扣件 |
| `AllFloors` | true | 所有楼层；false 只算当前楼层 |
| `SkipEmptyCabinets` | true | 跳过空柜，省开销 |
| `Verbose` | false | 打印每次注入明细 |

---

## 七、日志速查（`BepInEx\LogOutput.log`）

| 标记 | 含义 |
|---|---|
| `[BRIDGE] v1.5.0 loaded` | 启动成功 |
| `[BRIDGE] 挂钩 OK: xxx` | 该补丁挂上了 |
| `[BRIDGE][GCAND]` | 改装候选：`追加=N 兼容id=? 柜内命中=?`，行末带失败原因 |
| `[BRIDGE][GCHG]` | **装件扣件，`结果=True` 才算成功** |
| `[BRIDGE][GINST]` | 备用路径，正常情况为空 |
| `[BRIDGE][WMOD]` | 改装面板打开，显示读到几个柜子 |
| `[BRIDGE] 找不到 ZedMobileBase` | 房车未加载或版本不对，本 mod 停用 |

正常注入的日志长这样：

```
[BRIDGE][GCAND] 槽位=Aimer 候选=1 追加=22 兼容id=15 柜内命中=22 柜子=14 候选 1->23
[BRIDGE][GCHG]  从房车柜扣除部件 id=827 槽位=Gunstock 结果=True
```

---

## 八、失效排查

按顺序看：

1. `ZED MODS` 计数对不对（没加载就别往下查）
2. 日志有没有 `[BRIDGE] v1.5.0 loaded` 和 12 条 `挂钩 OK`（少一条就是签名变了）
3. 有没有 `找不到 ZedMobileBase` → 房车没加载，或类型名改了
4. `GCAND` 里 `柜子=0` → 柜子没读到，通常是房车版本变了或玩家不在车附近
5. `GCAND` 里 `追加=0` 但 `柜内命中>0` → 去重逻辑挡住了，或候选里已有同实例
6. `GCHG` 不出现但配件能装上 → 又是一个绕过 `ChangeGunPart` 的隐藏路径，需要重新 dump 面板回调

离线解析房车 API 的工具在 `zedprobe\AsmDump\`，改 `focus` 数组就能 dump 任意类型成员。

---

## 九、已知限制

- **联机不支持**：客机侧扣件没有走主机授权，可能不同步。只在单机安全。
- **房车 F11 自建家具**：走房车自己的"房车建材"箱结算，与本 mod 无关，本来就正常。
- **房车版本脆弱**：反射访问 `internal` 类型，作者重构即失效（会打警告，不会崩游戏）。
- **创意工坊不要发**：依赖他人私有实现，作者更新时会把维护责任转嫁给不知情的人；只发给同版本的人，并写明依赖版本。

---

## 十、版本历史

| 版本 | 变更 |
|---|---|
| 1.0.0 | 只接制作取材，判定用 `Contains`，实际一个柜子都没识别 |
| 1.1.0 | 改为枚举名硬匹配 + `StorageSize` 兜底，6 个主题柜全部识别 |
| 1.2.0 | 接入建造 / 修理取材（6 个挂钩） |
| 1.3.0 | 枪械改装诊断（发现候选追加不了） |
| 1.4.0 | 改装候选追加（`GetAvailableGunParts` 做兼容过滤）+ 尝试扣件 |
| 1.4.1 | 补全 `GetCandidates` 六个静默 return 的诊断 |
| 1.5.0 | 扣件改挂 `ChangeGunPart`，修复道具复制 |
