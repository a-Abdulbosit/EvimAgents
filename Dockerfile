# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Evim_agent_bot/Evim_agent_bot.csproj Evim_agent_bot/
RUN dotnet restore Evim_agent_bot/Evim_agent_bot.csproj

COPY . .
RUN dotnet publish Evim_agent_bot/Evim_agent_bot.csproj -c Release -o /app/out --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/out .

# The app reads $PORT at start-up (Render sets it). Without it, it listens on 8080.
USER app
ENTRYPOINT ["dotnet", "Evim_agent_bot.dll"]
