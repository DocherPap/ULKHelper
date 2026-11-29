# 游戏内命令

输入 `/ulk` 打开优雷卡助手。新指令采用“分组 + 动作”两级写法，不区分英文大小写，支持多个空格或制表符。

## 帮助、状态与停止

| 指令 | 功能 |
|---|---|
| `/ulk help` | 显示所有分组和简短用法 |
| `/ulk help nav` 或 `/ulk nav` | 显示导航分组的详细说明；其他分组相同 |
| `/ulk status` | 本地显示常用功能、导航、跟车、触发、兔子和Discord任务状态 |
| `/ulk stop` | 调用已有停止方法，停止本插件当前任务并按所有权恢复控制 |
| `/ulk emergency` | 调用已有紧急停止，停止移动/战斗控制并关闭自动组队选项 |

`/ulk cancel`、`/ulk 停止`、`/ulk 取消`等同于普通停止；`/ulk panic`、`/ulk 急停`等同于紧急停止。`/ulk ?`、`/ulk 帮助`等同于帮助。

## 两级指令

| 分组 | 动作 | 功能 |
|---|---|---|
| `ui` | `main` / `mini` / `hide` | 完整窗口 / 悬浮窗 / 隐藏两窗；隐藏不会停止任务 |
| `ui` | `common` / `items` / `weather` / `map` / `logos` | 打开常用、统计、天气、地图/自动化、文理页面 |
| `nav` | `flag` | 前往当前岛地图旗标 |
| `nav` | `camp` | 返回本岛营地 |
| `nav` | `crystal` | 前往最近水晶挂机 |
| `nav` | `leader` | 前往已记录的车头坐标 |
| `nav` | `entry` | 前往黄金港罗德尼入口；需要先自行离岛 |
| `fate` | `go` | 前往当前旗标附近FATE，复用未刷新/已刷新导航 |
| `fate` | `eat` | 吃旗标附近的活动FATE，复用等待开怪、接战及战后清理 |
| `fate` | `wait` | 等待附近NM开怪，沿用附近100米/头目加载等既有条件 |
| `fate` | `sync` | 提交等级同步命令 |
| `bunny` | `find` | 有指引财宝状态时，复用自动寻找宝藏完成一轮寻宝 |
| `follow` | `target` / `clear` | 将当前玩家目标设为车头 / 清除车头 |
| `follow` | `on` / `off` | 开始 / 停止跟车 |
| `follow` | `refresh` | 刷新岛民名单 |
| `island` | `wind` / `ice` / `fire` / `water` | 复用常用功能行程进入风/冰/火/水岛 |
| `dc` | `on` / `off` | 开启 / 关闭现有Discord接入 |
| `dc` | `stop` | 停止Discord当前任务，保留接入 |

示例：`/ulk nav crystal`、`/ulk fate eat`、`/ulk follow target`、`/ulk follow on`、`/ulk ui mini`。

界面和任务指令都调用原有方法，沿用坐骑、水晶比较、互斥、超时、头目判断和战斗所有权规则。提交提示表示请求已交给原流程，不等于已经移动、传送或完成战斗；可用`/ulk status`查看结果。开启Discord接入不会代替机器人凭据配置。

## 中文及旧写法

分组支持`窗口`、`导航`、`跟车/跟随`、`进岛`、`兔子`；`discord`与`dc`通用。常用中文动作示例：

- `/ulk 窗口 小窗`、`/ulk 窗口 统计`、`/ulk 窗口 地图`
- `/ulk 导航 营地`、`/ulk 导航 水晶`、`/ulk 导航 旗标`
- `/ulk fate 吃`、`/ulk fate 等待`、`/ulk fate 同步`
- `/ulk 跟车 目标`、`/ulk 跟车 开始`、`/ulk 跟车 停止`
- `/ulk 进岛 风`、`/ulk 进岛 冰`、`/ulk 进岛 火`、`/ulk 进岛 水`
- `/ulk 兔子 寻宝`、`/ulk dc 开启`、`/ulk dc 关闭`

岛名也支持`anemos/pagos/pyros/hydatos`；跟车动作支持`start/stop`。动作必须完整匹配，不采用模糊前缀猜测。

| 旧指令 | 等价新指令 |
|---|---|
| `/ulk refreshplayers` | `/ulk follow refresh` |
| `/ulk entrance` | `/ulk nav camp`（仍是本岛营地，不是黄金港入口） |
| `/ulk discord on` / `off` | `/ulk dc on` / `off` |
| `/ulk stop` | 保留原写法 |

缺少动作时只显示分组帮助；未知动作、多余参数或拼写错误只显示本地提示，不打开窗口或启动任务。此页说明的是插件内`/ulk`命令，不是Discord聊天命令。

## 验证

2026-11-24：main产品路由及codex/testing路由各84项离线检查通过，包含精确分派、旧别名、中文、大小写、各种空白、帮助不执行、额外参数/无效输入拒绝，以及隐藏/停止/紧急停止和Discord断开/取消的区别。测试入口仅在codex/testing的tools/CommandTests；不调用游戏操作。

构建与测试包记录见docs/CONTEXT.md；实际新命令尚未在游戏内执行，不以离线检查代替寻路或战斗实测。
