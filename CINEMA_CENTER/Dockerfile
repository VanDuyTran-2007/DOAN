FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/CineBook.Api/CineBook.Api.csproj src/CineBook.Api/
RUN dotnet restore src/CineBook.Api/CineBook.Api.csproj
COPY src/CineBook.Api/ src/CineBook.Api/
COPY src/CineBook.App/Models/Entities.cs src/CineBook.App/Models/Enums.cs src/CineBook.App/Models/MemberPricing.cs src/CineBook.App/Models/
COPY src/CineBook.App/Services/CinemaDistance.cs src/CineBook.App/Services/
COPY src/CineBook.App/Services/Mock/MockData.cs src/CineBook.App/Services/Mock/
RUN dotnet publish src/CineBook.Api/CineBook.Api.csproj --no-restore -c Release -o /publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN groupadd --force --gid 1000 render-secrets && usermod -aG render-secrets app
WORKDIR /app
COPY --from=build /publish .
USER app
CMD ["dotnet", "CineBook.Api.dll"]
