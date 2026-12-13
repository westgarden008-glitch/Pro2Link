# Pro2Link · Windows 蓝牙手柄助手

通过蓝牙把 Nintendo Switch 2 Pro 手柄连接到 Windows 电脑。助手将按键和摇杆输入转换为 XInput，并把支持震动的游戏反馈传回手柄。Steam 会显示 Xbox 360 控制器。

**非官方工具** · [下载 v1.6.0](https://github.com/westgarden008-glitch/Pro2Link/releases/tag/v1.6.0) · [使用说明](使用说明.txt) · [使用许可](LICENSE.txt)

个人可免费使用，也可免费转发完整、未改动的原版 ZIP。原创部分未授权商用或售卖。第三方材料沿用各自许可。

## 下载与准备

在本仓库的 **Releases** 页面打开 **v1.6.0**，展开 **Assets**，下载 `Pro2Link-1.6.0-with-notices.zip` 并解压。GitHub 自动生成的 Source code 压缩包仅供查看源码和自行编译。

- 已测试 Windows 11 x64 和任天堂原装 Switch 2 Pro 手柄，一次连接一只。其他电脑和固件的表现可能不同。
- 电脑需要低功耗蓝牙（BLE）和可用的 ViGEmBus 驱动。助手不包含驱动，也不会自动安装。
- ViGEmBus [已停止维护](https://docs.nefarius.at/projects/ViGEm/End-of-Life/)。如未安装，请先评估是否使用，再查看[原作者的发布页](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0)。
- 程序没有数字签名。请核对下载来源和下方校验值，无需关闭系统安全防护。

## 首次连接

1. 开启电脑蓝牙，拔掉手柄 USB 线。双击 `Pro2Link-1.6.0.exe`，点击「开始连接」。
2. 只按住 USB-C 充电口旁的 **SYNC 小圆键**，看到「蓝牙已接通」后松开。参见[任天堂官方顶部图的 6 号键](https://en-americas-support.nintendo.com/app/answers/detail/a_id/68527)。正面的 HOME 键会让手柄尝试连接原主机。
3. 在助手里拨动摇杆并点击「测试震动」。默认强度为 85%，可调节或关闭。
4. 打开 Steam → 设置 → 控制器，确认出现 Xbox 360 控制器。游戏期间可最小化助手，退出助手会断开虚拟手柄。

可按键位或键帽字母映射 ABXY。当前版本不支持体感、耳机和背键的独立映射。详见[使用说明](使用说明.txt)。

## 低延迟模式

默认开启，可切换并保存。连接后会向 Windows 请求较短的蓝牙连接间隔。系统与手柄决定实际参数，开启后可能增加功耗或影响其他蓝牙设备。详见 [Microsoft 连接参数文档](https://learn.microsoft.com/en-us/uwp/api/windows.devices.bluetooth.bluetoothlepreferredconnectionparameters)。

界面显示协商的连接间隔和约 10 秒内输入通知间隔的均值、最大值。游戏和显示器产生的延迟不在这些数字内。

## 震动偏好

选择模式后点击「测试震动」，可以比较同一组轻震、低频和高频。强度滑杆可调至 0–100%。

| 手感 | 特点 |
| --- | --- |
| 标准 | 保留 1.4.1 的力度变化 |
| 柔和 | 起振更缓，减少高频麻感 |
| 厚重 | 突出低频和碰撞感 |
| 清脆 | 强调短促的变化，减弱持续震动 |
| 细节 | 提高弱震辨识度，保留强震上限 |

新用户初始设置为「标准」85%。旧用户在首次保存前会沿用原有设置。点 **设为默认** 可保存手感、强度、震动开关、低延迟模式和 ABXY 布局。设置位于当前 Windows 用户的 %LOCALAPPDATA% 目录中。未保存的调整只影响本次运行。点击「恢复初始」再点「设为默认」可重置。

## 文件校验

在解压前，可用 PowerShell 的 `Get-FileHash .\Pro2Link-1.6.0-with-notices.zip` 查看 SHA-256。

| 文件 | SHA-256 |
| --- | --- |
| 发布压缩包 | `803000b2e816bca43381581506bbbb76ac462a47fd85e7a64a43b4ae6a136e61` |
| 解压后的 EXE | `0d210f4dc93dcb349734d49866339afc1ac6b28087148ac32c4f0af7ddac74eb` |

## 编译与测试

在 Windows 11 x64 上，使用 PowerShell 从仓库根目录运行 `.\source\build.ps1`，输出文件为 `source\Pro2Link-1.6.0.exe`。构建脚本调用本机 .NET Framework 编译器和 Windows 元数据。预编译程序的使用者无需运行脚本。

运行 `.\source\build.ps1 -Test` 可执行离线自测，覆盖按键、震动编码、输入间隔统计和新旧配置兼容。测试不需要连接手柄。

## 使用许可与声明

个人可免费使用，也可免费转发完整、未改动的原版 ZIP。原创部分未授权商用或售卖。第三方材料沿用各自许可。详见[个人免费使用与转发许可](LICENSE.txt)、[第三方说明](第三方说明.txt)与 [licenses](licenses/) 目录。

Pro2Link 由第三方独立开发，供 Windows 用户连接 Nintendo Switch 2 Pro 手柄。本项目与任天堂、Valve 和微软均无隶属、授权、赞助或合作关系。产品名称仅用于说明兼容性，商标归各自权利人所有。本包不包含游戏、任天堂固件、密钥或第三方驱动。

Pro2Link is an independent, unofficial Windows utility for the Nintendo Switch 2 Pro Controller. It is not affiliated with, authorized, sponsored or endorsed by Nintendo, Valve or Microsoft. Product names identify compatibility only. All trademarks belong to their respective owners. No games, Nintendo firmware, keys or third-party drivers are included.
