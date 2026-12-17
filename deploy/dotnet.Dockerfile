FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG COMPONENT
WORKDIR /code
COPY src/VehicleRadar.Infrastructure/VehicleRadar.Infrastructure.csproj src/VehicleRadar.Infrastructure/
COPY src/VehicleRadar.Api/VehicleRadar.Api.csproj src/VehicleRadar.Api/
COPY src/VehicleRadar.Worker/VehicleRadar.Worker.csproj src/VehicleRadar.Worker/
RUN dotnet restore "src/VehicleRadar.$COMPONENT/VehicleRadar.$COMPONENT.csproj"
COPY src/VehicleRadar.Infrastructure src/VehicleRadar.Infrastructure
COPY src/VehicleRadar.Api src/VehicleRadar.Api
COPY src/VehicleRadar.Worker src/VehicleRadar.Worker
RUN dotnet publish "src/VehicleRadar.$COMPONENT/VehicleRadar.$COMPONENT.csproj" --no-restore -c Release -o /publish -m:1 -p:UseSharedCompilation=false -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish .
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
USER $APP_UID
EXPOSE 8080
