# Build from the repository root:
#   docker build --platform linux/amd64 -f src/Lunair.Identity/Dockerfile -t lunair-identity .

# The SDK runs on the build machine's own architecture and compiles for the target one.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build
ARG TARGETARCH
WORKDIR /source

# Restore separately, so that packages are only downloaded again when the project file changes.
COPY src/Lunair.Identity/Lunair.Identity.csproj src/Lunair.Identity/
RUN dotnet restore src/Lunair.Identity -a $TARGETARCH -p:PublishReadyToRun=true

COPY src/Lunair.Identity/ src/Lunair.Identity/
# ReadyToRun precompiles the app for a faster start. Native AOT isn't an option: MVC, Razor Pages
# and ASP.NET Core Identity don't support it.
RUN dotnet publish src/Lunair.Identity --no-restore -a $TARGETARCH --no-self-contained \
    -p:PublishReadyToRun=true -o /app

# Chiseled: no shell or package manager. "extra" adds the culture and time zone data.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra
WORKDIR /app
COPY --from=build /app .
# Non-root user built into the .NET images. The app listens on port 8080.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Lunair.Identity.dll"]
