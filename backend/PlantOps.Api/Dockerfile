FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json NuGet.Config ./
COPY backend/PlantOps.Api/PlantOps.Api.csproj backend/PlantOps.Api/
RUN dotnet restore backend/PlantOps.Api/PlantOps.Api.csproj --configfile NuGet.Config
COPY backend/PlantOps.Api/ backend/PlantOps.Api/
RUN dotnet publish backend/PlantOps.Api/PlantOps.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
RUN mkdir -p /var/plantops/keys /bootstrap-output && chown -R $APP_UID:$APP_UID /var/plantops /bootstrap-output
COPY --from=build /app/publish/ ./
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=10s --timeout=5s --start-period=20s --retries=12 CMD ["dotnet", "PlantOps.Api.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "PlantOps.Api.dll"]
