// Licensed under the Apache License, Version 2.0 (the "License").
// You may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//     https://github.com/FastTunnel/FastTunnel/edit/v2/LICENSE
// Copyright (c) 2019 Gui.H

using System;

namespace FastTunnel.Client;

/// <summary>
/// ngrok 风格的命令入口说明与辅助命令：help / version / completion / config。
/// 隧道命令本身仍由 <see cref="TunnelCommand"/> 与 <see cref="PeerEnrollCommand"/> 落地，这里只做统一呈现。
/// </summary>
internal static class Cli
{
    internal static void PrintGeneralHelp()
    {
        Console.WriteLine("FastTunnel - 把本机服务开到公网，ngrok 风格的命令入口");
        Console.WriteLine();
        Console.WriteLine("USAGE:");
        Console.WriteLine("  FastTunnel.Client [command] [flags]");
        Console.WriteLine();
        Console.WriteLine("COMMANDS:");
        Console.WriteLine("  login       在浏览器登录账号，或保存节点接入令牌");
        Console.WriteLine("  logout      退出浏览器登录的账号");
        Console.WriteLine("  http        开一条 HTTP 隧道：公网域名 -> 本机端口");
        Console.WriteLine("  tcp         开一条 TCP 隧道：公网端口:本机端口");
        Console.WriteLine("  udp         开一条 UDP 隧道：公网端口:本机端口");
        Console.WriteLine("  p2p-enroll  用一次性入网码注册到 P2P 台账（码在服务端管理台签发）");
        Console.WriteLine("  p2p-pair    无服务端的 P2P 手动配对向导");
        Console.WriteLine("  p2p         同账号端口共享、查询和打洞连接");
        Console.WriteLine("  mesh        加入同账号 L3 私网，显示成员虚拟 IP");
        Console.WriteLine("  start       按 ftc.ini 启动常驻客户端");
        Console.WriteLine("  config      查看本机接入凭据与配置文件状态");
        Console.WriteLine("  completion  生成 bash / zsh 补全脚本");
        Console.WriteLine("  version     打印版本");
        Console.WriteLine("  help        查看帮助");
        Console.WriteLine();
        Console.WriteLine("EXAMPLES:");
        Console.WriteLine("  FastTunnel.Client http 8080                       发布本机 8080 的网站");
        Console.WriteLine("  FastTunnel.Client http 8080 --domain myapp        指定子域名标签");
        Console.WriteLine("  FastTunnel.Client tcp 2222:22                    公网 2222 转到本机 SSH");
        Console.WriteLine("  FastTunnel.Client udp 5353:53                    公网 5353 转到本机 DNS");
        Console.WriteLine("  FastTunnel.Client p2p-enroll                      交互式粘贴入网码，接入 P2P 私网");
        Console.WriteLine("  FastTunnel.Client p2p-pair share 3389             无服务端共享远程桌面");
        Console.WriteLine("  FastTunnel.Client p2p share 3389                  向同账号设备共享 TCP 3389");
        Console.WriteLine("  FastTunnel.Client start                           常驻运行配置里的隧道");
        Console.WriteLine();
        Console.WriteLine("FLAGS:");
        Console.WriteLine("  -h, --help      查看帮助");
        Console.WriteLine("  -v, --version   打印版本");
        Console.WriteLine();
        Console.WriteLine("运行 \"FastTunnel.Client help <command>\" 查看某个命令的详细用法。");
        Console.WriteLine("不带参数运行等同于 start；本机端口只能由命令给出，服务端只负责域名与固定端口。");
        Console.WriteLine("交互终端里开隧道会显示状态面板（映射/延迟/连接数/日志）；输出被重定向时只写日志。");
    }

    /// <summary>打印单个命令的帮助；返回 false 表示命令不存在，由调用方给出未知命令提示。</summary>
    internal static bool PrintCommandHelp(string command) => command switch
    {
        "login" => Print(TunnelCommand.PrintLoginHelp),
        "logout" => Print(() =>
        {
            Console.WriteLine("  FastTunnel.Client logout");
            Console.WriteLine("退出浏览器登录的账号，撤销本机账号会话。");
        }),
        "http" => Print(TunnelCommand.PrintHttpHelp),
        "tcp" => Print(() => TunnelCommand.PrintPortHelp(false)),
        "udp" => Print(() => TunnelCommand.PrintPortHelp(true)),
        "p2p-enroll" => Print(PeerEnrollCommand.PrintHelp),
        "p2p" => Print(CloudPeerCommand.PrintHelp),
        "mesh" => Print(() =>
        {
            Console.WriteLine("先在各台设备运行 login 登录同一账号，然后运行 mesh。");
            Console.WriteLine("支持 Windows 和 Linux，需要创建虚拟网卡的权限。按 Ctrl+C 退出。");
            Console.WriteLine("Windows：在管理员 PowerShell 里运行 .\\FastTunnel.Client.exe mesh。");
            Console.WriteLine("Linux：sudo env XDG_DATA_HOME=\"${XDG_DATA_HOME:-$HOME/.local/share}\" ./FastTunnel.Client mesh");
        }),
        "start" => Print(() =>
        {
            Console.WriteLine("按 ftc.ini 和本机凭据启动常驻客户端，兼容旧版 appsettings.ini 和 appsettings.json。");
            Console.WriteLine("  FastTunnel.Client start");
            Console.WriteLine("当前版本没有命名端点配置，start 不接受名称；临时隧道用 http / tcp / udp。");
        }),
        "config" => Print(() =>
        {
            Console.WriteLine("查看本机接入凭据与配置文件状态，不输出令牌明文。");
            Console.WriteLine("  FastTunnel.Client config");
            Console.WriteLine("首次接入用 login 登录账号，或运行 p2p-enroll 使用入网码。");
        }),
        "completion" => Print(() =>
        {
            Console.WriteLine("生成 shell 补全脚本，输出后由 shell 加载。");
            Console.WriteLine("  FastTunnel.Client completion bash");
            Console.WriteLine("  FastTunnel.Client completion zsh");
        }),
        "version" => Print(() => Console.WriteLine("打印客户端版本。")),
        "help" => Print(PrintGeneralHelp),
        _ => false,
    };

    internal static int Version()
    {
        Console.WriteLine($"FastTunnel.Client {VersionText()}");
        return 0;
    }

    /// <summary>状态面板与 version 命令共用的版本号，避免两处格式漂移。</summary>
    internal static string VersionText()
        => typeof(Cli).Assembly.GetName().Version?.ToString() ?? "dev";

    internal static int Completion(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("用法：FastTunnel.Client completion bash|zsh");
            return args.Length < 2 ? 2 : 0;
        }

        switch (args[1])
        {
            case "bash":
                Console.Write(BashCompletion);
                return 0;
            case "zsh":
                Console.Write(ZshCompletion);
                return 0;
            default:
                Console.Error.WriteLine($"不支持的 shell：{args[1]}（可用 bash、zsh）。");
                return 2;
        }
    }

    private static bool Print(Action action)
    {
        action();
        return true;
    }

    private const string BashCompletion = """
        _fasttunnel_client() {
          local cur="${COMP_WORDS[COMP_CWORD]}"
          local cmd="${COMP_WORDS[1]}"
          local commands="login logout http tcp udp p2p-enroll p2p-pair p2p mesh start config completion version help"
          local flags="-h --help -v --version"
          case "$cmd" in
            http) flags="--domain -d --addr -a --remote -r --udp -h --help" ;;
            tcp|udp) flags="--addr -a -h --help" ;;
            login) flags="--portal -h --help" ;;
            logout|p2p-enroll|mesh) flags="-h --help" ;;
            p2p) flags="share list connect -h --help" ;;
            completion) commands="bash zsh" ;;
            help) flags="" ;;
            *) flags="" ;;
          esac
          if (( COMP_CWORD == 1 )) || [[ "$cmd" == "help" ]]; then
            COMPREPLY=( $(compgen -W "$commands" -- "$cur") )
          else
            COMPREPLY=( $(compgen -W "$flags" -- "$cur") )
          fi
        }
        complete -F _fasttunnel_client ftc FastTunnel.Client
        """;

    private const string ZshCompletion = """
        #compdef ftc FastTunnel.Client
        local commands
        commands=(login logout http tcp udp p2p-enroll p2p-pair p2p mesh start config completion version help)
        _arguments '1:command:((login logout http tcp udp p2p-enroll p2p-pair p2p mesh start config completion version help))' '*::arg:->args'
        case "$state" in
          args)
            case "$words[1]" in
              http) _arguments '--domain=[子域名标签]:domain:' '--addr=[本机 IP]:addr:' '--remote=[远端端口]:port:' '--udp[使用 UDP]' ;;
              tcp|udp) _arguments '--addr=[本机 IP]:addr:' ;;
              login) _arguments '--portal=[HTTPS 门户地址]:url:' ;;
              p2p) _arguments '1:operation:(share list connect)' ;;
              completion) _arguments '1:shell:(bash zsh)' ;;
              help) _arguments "1:command:(${commands})" ;;
            esac
            ;;
        esac
        """;
}
