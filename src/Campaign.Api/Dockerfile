FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/Shared.Contracts/Shared.Contracts.csproj src/Shared.Contracts/
COPY src/Campaign.Api/Campaign.Api.csproj src/Campaign.Api/
RUN dotnet restore src/Campaign.Api/Campaign.Api.csproj

COPY src/Shared.Contracts/ src/Shared.Contracts/
COPY src/Campaign.Api/ src/Campaign.Api/
RUN dotnet publish src/Campaign.Api/Campaign.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime
WORKDIR /app

RUN apk add --no-cache icu-libs tzdata

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

EXPOSE 8080

USER $APP_UID
COPY --from=build /app/publish ./

ENTRYPOINT ["dotnet", "Campaign.Api.dll"]
