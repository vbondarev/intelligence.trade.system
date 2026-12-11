FROM mcr.microsoft.com/dotnet/aspnet:11.0.1 AS base
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

COPY src/ .

RUN test "$(dotnet --version)" = "11.0.100"

RUN dotnet restore Intelligence.TradeSystem.Identity.Migrations/Intelligence.TradeSystem.Identity.Migrations.csproj

RUN dotnet publish Intelligence.TradeSystem.Identity.Migrations/Intelligence.TradeSystem.Identity.Migrations.csproj \
    --configuration $BUILD_CONFIGURATION \
    --no-restore \
    --output /app/publish

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Intelligence.TradeSystem.Identity.Migrations.dll"]
