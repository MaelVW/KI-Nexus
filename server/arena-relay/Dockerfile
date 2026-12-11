# KI-Nexus Arena-Server für Unraid (oder jeden Docker-Host).
# Bauen:  docker build -t kinexus-arena .
# Starten: docker run -d --name kinexus-arena --restart unless-stopped -p 8080:8080 -v /mnt/user/appdata/kinexus-arena:/app/daten kinexus-arena
FROM node:22-alpine
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --omit=dev --no-audit --no-fund
COPY raum.js rangliste.js server.mjs ./
# Rangliste: Daten bleiben im Volume, auch bei neuem Container.
RUN mkdir -p /app/daten && chown node:node /app/daten
VOLUME /app/daten
ENV PORT=8080
EXPOSE 8080
USER node
CMD ["node", "server.mjs"]
