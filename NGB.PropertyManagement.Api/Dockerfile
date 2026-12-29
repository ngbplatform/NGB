FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER root
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*
USER $APP_UID
WORKDIR /app
EXPOSE 80
EXPOSE 443

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["NGB.PropertyManagement.Api/NGB.PropertyManagement.Api.csproj", "NGB.PropertyManagement.Api/"]
COPY ["NGB.Api/NGB.Api.csproj", "NGB.Api/"]
COPY ["NGB.AiAssistant/NGB.AiAssistant.csproj", "NGB.AiAssistant/"]
COPY ["NGB.AiAssistant.AspNetCore/NGB.AiAssistant.AspNetCore.csproj", "NGB.AiAssistant.AspNetCore/"]
COPY ["NGB.AiAssistant.Ollama/NGB.AiAssistant.Ollama.csproj", "NGB.AiAssistant.Ollama/"]
COPY ["NGB.Mcp/NGB.Mcp.csproj", "NGB.Mcp/"]
COPY ["NGB.Mcp.AspNetCore/NGB.Mcp.AspNetCore.csproj", "NGB.Mcp.AspNetCore/"]
COPY ["NGB.Hosting.AspNetCore/NGB.Hosting.AspNetCore.csproj", "NGB.Hosting.AspNetCore/"]
COPY ["NGB.Contracts/NGB.Contracts.csproj", "NGB.Contracts/"]
COPY ["NGB.Tools/NGB.Tools.csproj", "NGB.Tools/"]
COPY ["NGB.OpenTelemetry/NGB.OpenTelemetry.csproj", "NGB.OpenTelemetry/"]
COPY ["NGB.Application.Abstractions/NGB.Application.Abstractions.csproj", "NGB.Application.Abstractions/"]
COPY ["NGB.Core/NGB.Core.csproj", "NGB.Core/"]
COPY ["NGB.Communications/NGB.Communications.csproj", "NGB.Communications/"]
COPY ["NGB.Communications.Smtp/NGB.Communications.Smtp.csproj", "NGB.Communications.Smtp/"]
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
COPY ["NGB.PropertyManagement/NGB.PropertyManagement.csproj", "NGB.PropertyManagement/"]
COPY ["NGB.PropertyManagement.PostgreSql/NGB.PropertyManagement.PostgreSql.csproj", "NGB.PropertyManagement.PostgreSql/"]
COPY ["NGB.PostgreSql/NGB.PostgreSql.csproj", "NGB.PostgreSql/"]
COPY ["NGB.PropertyManagement.Runtime/NGB.PropertyManagement.Runtime.csproj", "NGB.PropertyManagement.Runtime/"]
RUN dotnet restore "NGB.PropertyManagement.Api/NGB.PropertyManagement.Api.csproj"
COPY . .
WORKDIR "/src/NGB.PropertyManagement.Api"
RUN dotnet build "./NGB.PropertyManagement.Api.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./NGB.PropertyManagement.Api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "NGB.PropertyManagement.Api.dll"]
