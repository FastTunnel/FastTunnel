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
