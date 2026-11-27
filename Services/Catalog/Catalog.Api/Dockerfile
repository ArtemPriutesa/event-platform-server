# Build context: repository root
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ["Services/EventCatalog/EventCatalog.Api/EventCatalog.Api.csproj", "Services/EventCatalog/EventCatalog.Api/"]
COPY ["Services/EventCatalog/EventCatalog.Bll/EventCatalog.Bll.csproj", "Services/EventCatalog/EventCatalog.Bll/"]
COPY ["Services/EventCatalog/EventCatalog.Dal/EventCatalog.Dal.csproj", "Services/EventCatalog/EventCatalog.Dal/"]
COPY ["Services/EventCatalog/EventCatalog.Domain/EventCatalog.Domain.csproj", "Services/EventCatalog/EventCatalog.Domain/"]
COPY ["Platform.ServiceDefaults/Platform.ServiceDefaults.csproj", "Platform.ServiceDefaults/"]
COPY ["Platform.EventBus/Platform.EventBus.csproj", "Platform.EventBus/"]
RUN dotnet restore "Services/EventCatalog/EventCatalog.Api/EventCatalog.Api.csproj"
COPY . .
RUN dotnet build "Services/EventCatalog/EventCatalog.Api/EventCatalog.Api.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Services/EventCatalog/EventCatalog.Api/EventCatalog.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "EventCatalog.Api.dll"]
