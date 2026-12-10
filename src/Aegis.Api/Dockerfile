# Build multi-stage: a imagem final só tem o runtime + binários publicados.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Aegis.Domain/ src/Aegis.Domain/
COPY src/Aegis.Contracts/ src/Aegis.Contracts/
COPY src/Aegis.Api/ src/Aegis.Api/
RUN dotnet publish src/Aegis.Api/Aegis.Api.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Aegis.Api.dll"]
