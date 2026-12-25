FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine as build
WORKDIR /app
EXPOSE 80
COPY . .
RUN dotnet restore TransferMulti.srv.csproj
# Release (l'image publiait du Debug) + ReadyToRun: code natif pre-compile pour linux-musl-x64,
# demarrage plus rapide et empreinte CPU reduite, sans dependance a la chaine native AOT (clang).
RUN dotnet publish -c Release -r linux-musl-x64 --self-contained false -p:PublishReadyToRun=true -o /app/published-app

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine as runtime
RUN apk add icu 
WORKDIR /app
COPY --from=build /app/published-app /app
ENTRYPOINT ["dotnet", "/app/TransferMulti.srv.dll"]
