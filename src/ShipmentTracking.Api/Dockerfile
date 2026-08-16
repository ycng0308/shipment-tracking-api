FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/ShipmentTracking.Api/ShipmentTracking.Api.csproj src/ShipmentTracking.Api/
RUN dotnet restore src/ShipmentTracking.Api/ShipmentTracking.Api.csproj

COPY src/ShipmentTracking.Api/ src/ShipmentTracking.Api/
RUN dotnet publish src/ShipmentTracking.Api/ShipmentTracking.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "ShipmentTracking.Api.dll"]
