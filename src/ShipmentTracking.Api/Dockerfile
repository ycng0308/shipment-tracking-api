FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ShipmentTracking.Api/ShipmentTracking.Api.csproj src/ShipmentTracking.Api/
RUN dotnet restore src/ShipmentTracking.Api/ShipmentTracking.Api.csproj

COPY src/ShipmentTracking.Api/ src/ShipmentTracking.Api/
RUN dotnet publish src/ShipmentTracking.Api/ShipmentTracking.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# The aspnet image already sets ASPNETCORE_HTTP_PORTS=8080. Setting ASPNETCORE_URLS as
# well overrides it and makes the app log a warning about the conflict on every start,
# for no gain — both name the same port.
EXPOSE 8080

ENTRYPOINT ["dotnet", "ShipmentTracking.Api.dll"]
