FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/Shared.Contracts/Shared.Contracts.csproj src/Shared.Contracts/
COPY src/Admin.Client/Admin.Client.csproj src/Admin.Client/
RUN dotnet restore src/Admin.Client/Admin.Client.csproj

COPY src/Shared.Contracts/ src/Shared.Contracts/
COPY src/Admin.Client/ src/Admin.Client/
RUN dotnet publish src/Admin.Client/Admin.Client.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime
WORKDIR /app

RUN apk add --no-cache icu-libs tzdata

ENV DOTNET_ENVIRONMENT=Production \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

USER $APP_UID
COPY --from=build /app/publish ./
COPY --from=build /src/src/Admin.Client/samples ./samples

ENTRYPOINT ["dotnet", "Admin.Client.dll"]
