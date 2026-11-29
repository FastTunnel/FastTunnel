#See https://aka.ms/containerfastmode to understand how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
WORKDIR /app
EXPOSE 80
EXPOSE 443

# 管理台前端：vite 把产物写到 ../FastTunnel.Server/dashboard-ui（见 dashboard/vite.config.ts）。
# 锁文件先拷一层，前端源码没变时 npm ci 这一层能命中缓存。
FROM node:24-alpine AS dashboard
WORKDIR /src/dashboard
COPY dashboard/package.json dashboard/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY dashboard/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
# Directory.Build.props 里放着 TargetFramework=net11.0，必须在 restore 之前就位，
# 否则 restore 阶段各工程拿不到目标框架
COPY ["Directory.Build.props", "./"]
COPY ["FastTunnel.Server/FastTunnel.Server.csproj", "FastTunnel.Server/"]
COPY ["FastTunnel.Core/FastTunnel.Core.csproj", "FastTunnel.Core/"]
COPY ["FastTunnel.Api/FastTunnel.Api.csproj", "FastTunnel.Api/"]
COPY ["FastTunnel.Hosting/FastTunnel.Hosting.csproj", "FastTunnel.Hosting/"]
RUN dotnet restore "FastTunnel.Server/FastTunnel.Server.csproj"
COPY . .
# 管理台产物（dashboard-ui）不在 git 里，由下面的 dashboard 阶段现场构建，
# 拷进来后 csproj 的 Content 项会随 build/publish 落到 /app/dashboard-ui
COPY --from=dashboard /src/FastTunnel.Server/dashboard-ui ./FastTunnel.Server/dashboard-ui
WORKDIR "/src/FastTunnel.Server"
# 关掉打包：Directory.Build.props 默认 GeneratePackageOnBuild=true，而 .dockerignore
# 排除了 README.md、Hosting 又把它当包内 README，打包会 NU5019 直接构建失败；
# 镜像构建不需要 nupkg
RUN dotnet build "FastTunnel.Server.csproj" -c Release -p:GeneratePackageOnBuild=false -o /app/build

FROM build AS publish
RUN dotnet publish "FastTunnel.Server.csproj" -c Release -p:GeneratePackageOnBuild=false -o /app/publish

FROM base AS final
#RUN mkdir -p /vols
WORKDIR /app
COPY --from=publish /app/publish/config /vols/config
COPY --from=publish /app/publish .
COPY ./start.sh .
ENTRYPOINT ["/bin/bash","./start.sh"]
#ENTRYPOINT ["dotnet", "FastTunnel.Server.dll"]

# ---------------- 云控制面 FastTunnel.Control ----------------
# 与服务端同一个 Dockerfile、不同 --target：控制面只依赖 Contracts，不碰 dashboard 前端阶段，
# 也不需要在镜像里带 config 模板——域名、签名密钥、库路径全部由部署清单的环境变量给。
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS control-build
WORKDIR /src
COPY ["Directory.Build.props", "./"]
COPY ["FastTunnel.Control/FastTunnel.Control.csproj", "FastTunnel.Control/"]
COPY ["FastTunnel.Contracts/FastTunnel.Contracts.csproj", "FastTunnel.Contracts/"]
RUN dotnet restore "FastTunnel.Control/FastTunnel.Control.csproj"
COPY . .
WORKDIR "/src/FastTunnel.Control"
RUN dotnet publish "FastTunnel.Control.csproj" -c Release -p:GeneratePackageOnBuild=false -o /app/publish

FROM base AS control
WORKDIR /app
EXPOSE 1394
# 监听地址的放开要靠部署清单传 --urls：本仓 appsettings 里的 "Urls" 是开发用的 127.0.0.1，
# 在 net11 宿主里它压得过下面这个环境变量，只有命令行参数能盖住它。环境变量留着给
# 直接 docker run 且不带参数的场景兜底（镜像内配置被删时生效）。
ENV ASPNETCORE_URLS=http://0.0.0.0:1394
COPY --from=control-build /app/publish .
ENTRYPOINT ["dotnet", "FastTunnel.Control.dll"]
