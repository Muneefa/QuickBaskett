# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first so Docker can cache packages when only code changes.
COPY Directory.Build.props QuickBasket.slnx ./
COPY src/QuickBasket.Domain/*.csproj         src/QuickBasket.Domain/
COPY src/QuickBasket.Payments/*.csproj       src/QuickBasket.Payments/
COPY src/QuickBasket.Application/*.csproj    src/QuickBasket.Application/
COPY src/QuickBasket.Infrastructure/*.csproj src/QuickBasket.Infrastructure/
COPY src/QuickBasket.Api/*.csproj            src/QuickBasket.Api/
RUN dotnet restore src/QuickBasket.Api/QuickBasket.Api.csproj
COPY src/ src/
RUN dotnet publish src/QuickBasket.Api/QuickBasket.Api.csproj -c Release -o /app --no-restore

# ---- run ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
# The image's built-in non-root user; it cannot write outside /app.
USER $APP_UID
ENTRYPOINT ["dotnet", "QuickBasket.Api.dll"]
