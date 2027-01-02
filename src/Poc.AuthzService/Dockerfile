# Build context is the repository root:  docker build -f src/Poc.AuthzService/Dockerfile .
# The platform's authorisation service. It keeps nothing of its own, so several copies can run side by side.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .editorconfig ./
COPY src/ src/
RUN dotnet publish src/Poc.AuthzService/Poc.AuthzService.csproj -c Release -o /app/publish --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_URLS=http://0.0.0.0:5070
EXPOSE 5070
USER app
ENTRYPOINT ["dotnet", "Poc.AuthzService.dll"]
