FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
WORKDIR /src
COPY src/ .
RUN test "$(dotnet --version)" = "11.0.100"

RUN dotnet restore Intelligence.TradeSystem.Realtime.E2eDriver/Intelligence.TradeSystem.Realtime.E2eDriver.csproj
RUN dotnet publish Intelligence.TradeSystem.Realtime.E2eDriver/Intelligence.TradeSystem.Realtime.E2eDriver.csproj -c Release --no-restore -o /publish
FROM mcr.microsoft.com/dotnet/aspnet:11.0.1
WORKDIR /app
COPY --from=build /publish .
COPY --from=build /src/Intelligence.TradeSystem.Api/appsettings.json ./fixture/appsettings.json
COPY --from=build /src/Intelligence.TradeSystem.Api/Configuration/recommendation-policy.json ./fixture/Configuration/recommendation-policy.json
ENTRYPOINT ["dotnet", "Intelligence.TradeSystem.Realtime.E2eDriver.dll"]
