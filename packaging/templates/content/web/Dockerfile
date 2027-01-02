FROM node:26.13.1 AS build
WORKDIR /app
COPY . .
RUN if [ -f .ngb-packages/ui.tgz ]; then npm cache add .ngb-packages/ui.tgz --ignore-scripts; fi \
    && npm ci --strict-allow-scripts --workspaces=false --engine-strict
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.29-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080
