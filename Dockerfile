FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Banking-Multi-Agent-Assistant.csproj ./
RUN dotnet restore Banking-Multi-Agent-Assistant.csproj
COPY . ./
RUN dotnet publish Banking-Multi-Agent-Assistant.csproj --configuration Release --output /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish ./
USER $APP_UID
ENTRYPOINT ["dotnet", "Banking-Multi-Agent-Assistant.dll"]
