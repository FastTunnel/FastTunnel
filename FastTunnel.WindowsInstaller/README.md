# Windows 安装版

Windows x64 离线 MSI 将桌面程序和 L3 服务安装到 Program Files。首次安装向导包含许可协议、桌面安装目录、安装确认和进度页。桌面程序可选择安装位置，具有系统权限的 L3 服务固定安装在 Program Files。升级和修复沿用原目录，改目录需先卸载。安装需要管理员授权。通过开始菜单打开桌面程序后，L3 网卡和路由由 FastTunnel L3（服务名 `FastTunnelMesh`）处理。Web、TCP、UDP 和 P2P 端口共享继续由桌面程序运行。

「开机自启」控制登录后的桌面启动。「无人登录时保持 L3 在线」控制服务是否保存当前 L3 连接并在系统启动时恢复。默认关闭无人值守。关闭桌面后，普通 L3 会话会在租约到期时停止。服务只接受安装用户的本机请求。以 SYSTEM 部署时，Windows 的本机控制台用户会成为服务所有者。

L3 停止时会删除自动生成的防火墙规则。完整卸载时，安装程序会在停止服务后再次删除安装版的两条专用规则，清理由异常退出留下的规则。设备备注和用户自行创建的防火墙规则保留。

## 构建和签名

使用 Windows x64、当前仓库所需的 .NET SDK 和 Visual Studio C++ 构建工具（含 Windows SDK）构建。MSI 和便携版使用 Native AOT 发布，运行时可直接离线启动。

```powershell
pwsh -File FastTunnel.WindowsInstaller/build-msi.ps1
```

测试包位于 `publish/desktop`，文件名包含 `-unsigned`。发布更新时递增安装项目的 `MsiVersion`。正式包需要 Windows SDK 的 SignTool，以及当前签名用户证书库中有私钥的受信任代码签名证书。

```powershell
pwsh -File FastTunnel.WindowsInstaller/build-msi.ps1 -SignTool 'C:\Path\To\signtool.exe' -CertificateThumbprint '<thumbprint>'
```

脚本保留已通过 Authenticode 验证的签名，签署其余桌面和服务 PE 文件，再签名并验证 MSI。Wintun 使用官方签名的发行二进制和随附许可证。

## Windows 安装验收

在干净的 Windows x64 虚拟机里，用目标 Windows 用户运行安装包并完成一次 UAC 授权。打开开始菜单中的 FastTunnel，登录并开启 L3，确认桌面进程以普通权限运行并能与另一台设备互通。分别测试启用和关闭无人值守后重启，以及覆盖升级、卸载后服务和 FastTunnel 自有网卡的清理。静默安装使用 `msiexec /i <包路径> /qn /norestart`。首次静默安装也可以用 `FASTTUNNELDESKTOPDIR="D:\Apps\FastTunnel"` 指定桌面目录。

## Microsoft Store

在 Partner Center 选择 Win32 的 MSI/EXE 提交。将签名后的离线 MSI 上传到稳定的版本化 HTTPS 地址。同一地址的二进制提交后保持不变。安装指令使用 `/qn /norestart`，在认证备注披露 Wintun 驱动、FastTunnel L3 服务和安装时的 UAC，并提供测试账号和验证步骤。商店审核通过后才可作为商店版发布。

- [MSI 和 EXE 包要求](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements)
- [Microsoft Store 政策 §10.2.4 和 §10.2.9](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- [Wintun 官方发行与许可](https://www.wintun.net/)
