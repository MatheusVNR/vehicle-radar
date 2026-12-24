FROM node:22-alpine AS build
WORKDIR /code
COPY src/VehicleRadar.Web/package*.json ./
RUN --mount=type=cache,target=/root/.npm npm ci --no-audit --no-fund --maxsockets=5
COPY src/VehicleRadar.Web/ ./
RUN npm run build

FROM nginxinc/nginx-unprivileged:stable-alpine
COPY deploy/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /code/dist /usr/share/nginx/html
EXPOSE 8080
