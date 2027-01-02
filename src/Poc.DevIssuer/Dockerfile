# Build context is the repository root:  docker build -f src/Poc.DevIssuer/Dockerfile .
# The stub token issuer. It refuses to start unless ASPNETCORE_ENVIRONMENT=Development, and docker-compose.yml publishes its
# port on localhost only. CI builds and runs it (.github/workflows/ci.yml).

FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig ./
COPY src/ src/
RUN dotnet publish src/Poc.DevIssuer/Poc.DevIssuer.csproj -c Release -o /app/publish --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://0.0.0.0:5090
EXPOSE 5090
USER app
ENTRYPOINT ["dotnet", "Poc.DevIssuer.dll"]
