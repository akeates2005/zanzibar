# Build context is the repository root:  docker build -f src/Poc.Api/Dockerfile .
# The image contains the API and the built client: the API serves the client's static files itself (PRD: Run-time defaults).
# CI builds and runs it through docker-compose.yml (.github/workflows/ci.yml). `npm run e2e:published` rehearses the same publish
# output and configuration natively.

FROM node:22.24.0-alpine@sha256:83d923b3c7447fd998cbada9d918d67f64efc7375a104f4ce681f0e8cd496400 AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
# Served by the API, so the client calls the API on its own origin (an empty base URL means a relative one). The issuer is
# reached by the browser at its published address.
ARG VITE_ISSUER_URL=http://localhost:5090
ENV VITE_API_URL="" VITE_ISSUER_URL=${VITE_ISSUER_URL}
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig ./
COPY src/ src/
COPY authz/ authz/
RUN dotnet publish src/Poc.Api/Poc.Api.csproj -c Release -o /app/publish --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
COPY --from=web /web/dist ./wwwroot
ENV ASPNETCORE_URLS=http://0.0.0.0:5080
EXPOSE 5080
# The aspnet image ships a non-root `app` user. Every secret and address comes from the environment (see docker-compose.yml).
USER app
ENTRYPOINT ["dotnet", "Poc.Api.dll"]
