FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["Masaryk.Web/Masaryk.Web.fsproj", "Masaryk.Web/"]
COPY ["Masaryk.Postgres/Masaryk.Postgres.fsproj", "Masaryk.Postgres/"]
COPY ["Masaryk.Configuration/Masaryk.Configuration.fsproj", "Masaryk.Configuration/"]
RUN dotnet restore "Masaryk.Web/Masaryk.Web.fsproj"
COPY . .
RUN dotnet publish "Masaryk.Web/Masaryk.Web.fsproj" -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Login keys. A new named volume mounted here takes over this owner.
RUN mkdir /keys && chown $APP_UID /keys
ENV DASHBOARD_KEYS=/keys
USER $APP_UID
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Masaryk.Web.dll"]
