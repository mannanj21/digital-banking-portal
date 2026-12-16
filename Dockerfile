FROM node:24.19.0-bookworm-slim AS frontend-build
WORKDIR /frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci --ignore-scripts
COPY frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS backend-build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY backend/src/Banking.Api/Banking.Api.csproj backend/src/Banking.Api/packages.lock.json backend/src/Banking.Api/
RUN dotnet restore backend/src/Banking.Api/Banking.Api.csproj --locked-mode
COPY backend/src/Banking.Api/ backend/src/Banking.Api/
COPY prompts/ prompts/
COPY evaluation/golden-tickets.json evaluation/
RUN dotnet publish backend/src/Banking.Api/Banking.Api.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16 AS runtime
WORKDIR /app
RUN install -d -m 0700 -o "$APP_UID" /portal-keys
COPY --from=backend-build /app/ ./
COPY --from=frontend-build /frontend/dist/ ./wwwroot/
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Banking.Api.dll"]
