# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Cache de dependências
COPY ["src/MarcenariaAssistente.Domain/MarcenariaAssistente.Domain.csproj", "src/MarcenariaAssistente.Domain/"]
COPY ["src/MarcenariaAssistente.Application/MarcenariaAssistente.Application.csproj", "src/MarcenariaAssistente.Application/"]
COPY ["src/MarcenariaAssistente.Infrastructure/MarcenariaAssistente.Infrastructure.csproj", "src/MarcenariaAssistente.Infrastructure/"]
COPY ["src/MarcenariaAssistente.Api/MarcenariaAssistente.Api.csproj", "src/MarcenariaAssistente.Api/"]
COPY ["tests/MarcenariaAssistente.Tests/MarcenariaAssistente.Tests.csproj", "tests/MarcenariaAssistente.Tests/"]
COPY ["MarcenariaAssistente.slnx", "./"]

RUN dotnet restore "src/MarcenariaAssistente.Api/MarcenariaAssistente.Api.csproj"

# Build e Publish
COPY . .
WORKDIR "/src/src/MarcenariaAssistente.Api"
RUN dotnet publish "MarcenariaAssistente.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Runtime leve otimizado para o Render Free (512MB RAM)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# Instalar fontes necessárias para QuestPDF renderizar texto de forma idêntica e sem falhas no Linux
RUN apt-get update && apt-get install -y --no-install-recommends \
    fontconfig \
    fonts-dejavu-core \
    fonts-liberation \
    libgdiplus \
    && fc-cache -fv \
    && rm -rf /var/lib/apt/lists/*

# Limitações de memória do Garbage Collector do .NET para container de 512MB
ENV DOTNET_gcServer=0 \
    DOTNET_gcConcurrent=0 \
    DOTNET_GCHeapHardLimitPercent=75 \
    ASPNETCORE_ENVIRONMENT=Production \
    PORT=8080

EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "MarcenariaAssistente.Api.dll"]
