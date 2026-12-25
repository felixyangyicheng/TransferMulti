FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine as build
WORKDIR /src

# Contexte = racine du depot. On copie d'abord la configuration partagee et le csproj seul :
# la couche 'restore' n'est invalidee que si les dependances changent, plus a chaque modif de code.
COPY Directory.Build.props global.json ./
COPY TransferMulti.srv/TransferMulti.srv.csproj TransferMulti.srv/
RUN dotnet restore TransferMulti.srv/TransferMulti.srv.csproj

COPY . .
EXPOSE 80
# Release (l'image publiait du Debug) + ReadyToRun: code natif pre-compile pour linux-musl-x64,
# demarrage plus rapide et empreinte CPU reduite, sans dependance a la chaine native AOT (clang).
RUN dotnet publish TransferMulti.srv/TransferMulti.srv.csproj -c Release -r linux-musl-x64 --self-contained false -p:PublishReadyToRun=true -o /app/published-app

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine as runtime
RUN apk add icu 
WORKDIR /app
COPY --from=build /app/published-app /app
ENTRYPOINT ["dotnet", "/app/TransferMulti.srv.dll"]
