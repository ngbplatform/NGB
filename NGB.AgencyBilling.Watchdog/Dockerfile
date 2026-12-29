FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 80
EXPOSE 443

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["NGB.AgencyBilling.Watchdog/NGB.AgencyBilling.Watchdog.csproj", "NGB.AgencyBilling.Watchdog/"]
COPY ["NGB.Watchdog/NGB.Watchdog.csproj", "NGB.Watchdog/"]
COPY ["NGB.Api/NGB.Api.csproj", "NGB.Api/"]
COPY ["NGB.Contracts/NGB.Contracts.csproj", "NGB.Contracts/"]
COPY ["NGB.Tools/NGB.Tools.csproj", "NGB.Tools/"]
COPY ["NGB.OpenTelemetry/NGB.OpenTelemetry.csproj", "NGB.OpenTelemetry/"]
COPY ["NGB.Application.Abstractions/NGB.Application.Abstractions.csproj", "NGB.Application.Abstractions/"]
COPY ["NGB.Core/NGB.Core.csproj", "NGB.Core/"]
COPY ["NGB.Communications/NGB.Communications.csproj", "NGB.Communications/"]
COPY ["NGB.Runtime/NGB.Runtime.csproj", "NGB.Runtime/"]
COPY ["NGB.Accounting/NGB.Accounting.csproj", "NGB.Accounting/"]
COPY ["NGB.Definitions/NGB.Definitions.csproj", "NGB.Definitions/"]
COPY ["NGB.Metadata/NGB.Metadata.csproj", "NGB.Metadata/"]
COPY ["NGB.OperationalRegisters/NGB.OperationalRegisters.csproj", "NGB.OperationalRegisters/"]
COPY ["NGB.ReferenceRegisters/NGB.ReferenceRegisters.csproj", "NGB.ReferenceRegisters/"]
COPY ["NGB.Attachments/NGB.Attachments.csproj", "NGB.Attachments/"]
COPY ["NGB.Notes/NGB.Notes.csproj", "NGB.Notes/"]
COPY ["NGB.Attachments.MinIO/NGB.Attachments.MinIO.csproj", "NGB.Attachments.MinIO/"]
COPY ["NGB.Persistence/NGB.Persistence.csproj", "NGB.Persistence/"]
RUN dotnet restore "NGB.AgencyBilling.Watchdog/NGB.AgencyBilling.Watchdog.csproj"
COPY . .
WORKDIR "/src/NGB.AgencyBilling.Watchdog"
RUN dotnet build "./NGB.AgencyBilling.Watchdog.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./NGB.AgencyBilling.Watchdog.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "NGB.AgencyBilling.Watchdog.dll"]
