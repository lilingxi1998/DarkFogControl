# 黑雾操控 · DarkFogControl

在《戴森球计划》的 UXAssist 面板中管理黑雾。你可以只清理当前星球的移动单位、保留基地，也可以调整威胁、处理废墟，或将指定范围内的巢穴和基地升至满级。

| 项目 | 信息 |
|---|---|
| 版本 | 1.0.0 |
| 作者 | [lilingxi1998](https://github.com/lilingxi1998) |
| 编写说明 | 使用 GPT 和 DEEPSEEK 编写 |
| 适配游戏 | 0.10.35.29659 |
| 依赖 | BepInEx 5.4.17、UXAssist 1.6.5（另行安装） |

## 安装

1. 退出游戏并备份存档，安装上述依赖。
2. 从 [发布页](https://github.com/lilingxi1998/DarkFogControl/releases) 下载 `lilingxi1998-DarkFogControl-1.0.0.zip`。取出 `DarkFogControl.dll`，放入游戏目录下的 `BepInEx/plugins/DarkFogControl/`。目录不存在时请新建。
3. 启动游戏，打开 UXAssist → **黑雾操控**。首次启动会生成 `BepInEx/config/lilingxi1998.plugin.DarkFogControl.cfg`。

## 先选操作范围

**清理、摧毁和升满级会改变存档。** 建议先另存一份。只想暂时清空战场时，点击「清理地面单位」即可，不要选择「彻底摧毁基地」。

| 面板按钮 | 作用 |
|---|---|
| 清理地面单位 | 清除当前星球的黑雾移动单位，保留建筑和基地核心。 |
| 清理地面建筑 | 清除当前星球核心以外的黑雾建筑，保留地面单位。 |
| 彻底摧毁基地 | 摧毁当前星球的地面黑雾基地，包括核心。 |
| 删除地面无主废墟 | 清理当前星球未被基地或地热发电站占用的基地坑废墟。 |
| 地热废墟建造 | 进入地热废墟建造模式。只忽略地热资源要求，仍需满足地基等建造条件。 |
| 太空巢穴升满级 | 将当前恒星系的黑雾巢穴升至满级。 |
| 地面基地升满级 | 将当前星球的地面黑雾基地升至满级。 |
| 全星系召唤发射 | 为当前恒星系内处于召唤状态的信标安排中继站发射。需要可用的黑雾巢穴和中继船坞。 |

## 持续生效的开关

五个开关**默认全部关闭**，可以单独启用。只想清理一次时请使用上方按钮。手动编辑配置时，在 `[DarkFogControl]` 组中查找对应的键。

| 开关 | 配置键 |
|---|---|
| 太空巢穴降压 | `SuperThreatReducerHiveEnabled` |
| 地面基地降压 | `SuperThreatReducerGroundEnabled` |
| 停止中继站发射 | `RelayLaunchDisabled` |
| 持续清理地面单位 | `AutoClearGroundUnitsEnabled` |
| 持续清理地面建筑 | `AutoClearGroundBuildingsEnabled` |

## 卸载

退出游戏后移除 `DarkFogControl.dll`。关闭开关或卸载插件不会撤销已保存的清理、摧毁和等级变化。如需恢复操作前的状态，请读取备份存档。

## 来源与致谢

本项目基于 [liantian-cn/DSPmod](https://github.com/liantian-cn/DSPmod) 的 HardFog 0.0.26 改写，感谢原作者及 UXAssist 项目。
