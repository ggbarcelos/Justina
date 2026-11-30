FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS publish
WORKDIR /src
COPY . .
ARG PROJECT_PATH
RUN dotnet restore "$PROJECT_PATH"
RUN dotnet publish "$PROJECT_PATH" --configuration Release --output /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0 AS api
WORKDIR /app
COPY --from=publish /app/publish .
RUN mkdir -p /var/lib/justina/keyring && chown -R "$APP_UID:$APP_UID" /var/lib/justina
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Justina.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0 AS worker
WORKDIR /app
COPY --from=publish /app/publish .
RUN sed -i -E 's@http://((archive|security|ports)\.ubuntu\.com/)@https://\1@' /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get -o Acquire::Retries=3 -o Acquire::https::Timeout=30 update --error-on=any \
    && apt-get -o Acquire::Retries=3 -o Acquire::https::Timeout=30 install -y --no-install-recommends \
        poppler-utils tesseract-ocr tesseract-ocr-por tesseract-ocr-osd \
    && rm -rf /var/lib/apt/lists/*
RUN mkdir -p /var/lib/justina/keyring && chown -R "$APP_UID:$APP_UID" /var/lib/justina
USER $APP_UID
ENTRYPOINT ["dotnet", "Justina.Worker.dll"]

FROM nginx:1.27.5-alpine3.21 AS pwa
COPY --from=publish /app/publish/wwwroot/ /usr/share/nginx/html/
COPY deploy/local/pwa.conf /etc/nginx/conf.d/default.conf
EXPOSE 80
