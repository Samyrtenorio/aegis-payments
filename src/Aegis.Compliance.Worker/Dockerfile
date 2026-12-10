FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/Aegis.Contracts/ src/Aegis.Contracts/
COPY src/Aegis.Compliance.Worker/ src/Aegis.Compliance.Worker/
RUN dotnet publish src/Aegis.Compliance.Worker/Aegis.Compliance.Worker.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /app .
USER app
ENTRYPOINT ["dotnet", "Aegis.Compliance.Worker.dll"]
