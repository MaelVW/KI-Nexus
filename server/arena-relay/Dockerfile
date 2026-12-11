# KI-Nexus Arena-Server für Unraid (oder jeden Docker-Host).
# Bauen:  docker build -t kinexus-arena .
# Starten: docker run -d --name kinexus-arena --restart unless-stopped -p 8080:8080 kinexus-arena
FROM node:22-alpine
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci --omit=dev --no-audit --no-fund
COPY raum.js server.mjs ./
ENV PORT=8080
EXPOSE 8080
USER node
CMD ["node", "server.mjs"]
