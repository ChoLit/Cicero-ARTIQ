# 上机前请先读

原版 Cicero 由 [Aviv Keshet](https://github.com/akeshet/Cicero-Word-Generator) 开发。本项目由 ChoLit 在 Cicero-FastRepeat v4.2.0-rc.1 基础上独立维护。使用原版测控方法发表成果时，请引用 [Aviv Keshet 与 Wolfgang Ketterle 的论文](https://doi.org/10.1063/1.4773536)。

## 从空白配置开始

1. 将项目解压到可写目录。运行 ReleaseBuilds/Cicero 中的 **Cicero - ARTIQ.exe**。请保留同目录的 DLL 和配置文件。只打开可信来源的 .set 和 .seq。程序可能沿用本机旧配置。
2. 打开 **ARTIQ Hardware Configuration**，导入自己的 device_db.py 或使用设备向导。核对控制器地址、时钟、DIO 整组方向、射频端口、衰减及输出上限。将实际使用的通道加入逻辑通道表。
3. 在 **ARTIQ → Sequence** 建立组，添加时间步。右键设置时间单位和变量。每个 DDS 通道单独选用常量或波形。若两路分别承担调幅和调相，请核对实际接线及两路波形的起止位置。通道名下的 cal? 表示按实测曲线反查光功率，未校准时不要勾选。Override 和 Dwell 仍使用射频幅度。
4. 在 **DDS Waveform** 编辑波形，核对采样周期、点数和最短时间步。不同设备的时钟不一定相同。先用预览检查波形与末态。
5. 在 Trigger 区选择一根闲置、初始为低的 NI 数字输出和 ARTIQ 输入，点击 Map。Cicero 首个启用步骤用于 Dwell。后续时间步可选择不同组。程序自动产生上升沿，一根线按预定顺序依次触发各组。不要再手工编辑这根线。
6. 保存配套的 .set 和 .seq，另存原版备份。运行 Check shot 和 Check list。检查并不会发脉冲。旧版客户端重存可能丢失 ARTIQ 扩展。

## 实验安全

先勾选 Override 中的 Preview only 做离线编辑。首次真机接管会重置 Core，TTL 和 RF 关断，Zotino 清零，射频相位重新开始。未覆盖通道仅恢复最近确认的静态末态，未知则关闭。取消勾选单路与 Release All 的行为不同。后者会清零并断开连接。

Dwell 不需要 NI 触发。手动 Output Now 可能保持输出。先用 Release Output Now 释放，再进入 Run。正常退出时，保存提示选取消不会改变输出。确认退出后客户端会等待释放回执。断电、进程崩溃、断网或设备故障时，软件无法保证输出状态。关键光路和磁场必须有独立联锁。

此版本仅完成离线回归。不要直接接实验负载尝试。先用隔离接线和示波器检查触发、包络、相位、循环以及停止后的实际电平。公开版保留本地 .clg 日志，MySQL 另行编译。服务器须安装对应的驱动。
