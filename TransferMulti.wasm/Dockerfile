# Image statique du client Blazor WASM. Contexte de build = racine du depot :
#   docker build -f TransferMulti.wasm/Dockerfile -t transfer_multi_wasm <racine>
FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY TransferMulti.wasm/TransferMulti.wasm.csproj TransferMulti.wasm/
RUN dotnet restore TransferMulti.wasm/TransferMulti.wasm.csproj
COPY . .
RUN dotnet publish TransferMulti.wasm/TransferMulti.wasm.csproj -c Release -o /app/published-app

FROM caddy:2-alpine AS runtime
WORKDIR /srv
COPY --from=build /app/published-app/wwwroot /srv
COPY TransferMulti.wasm/Caddyfile /etc/caddy/Caddyfile
EXPOSE 80
