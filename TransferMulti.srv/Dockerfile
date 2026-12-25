FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine as build
WORKDIR /app
EXPOSE 80
COPY . .
RUN dotnet restore TransferMulti.srv.csproj
RUN dotnet publish -o /app/published-app

FROM mcr.microsoft.com/dotnet/aspnet:11.0-alpine as runtime
RUN apk add icu 
WORKDIR /app
COPY --from=build /app/published-app /app
ENTRYPOINT ["dotnet", "/app/TransferMulti.srv.dll"]
