import { randomBytes } from 'node:crypto'
import { writeFile } from 'node:fs/promises'

export async function initializeConfiguration(path, email) {
  if (!email || !/^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$/.test(email)) {
    throw new Error('Usage: node infrastructure/configure.mjs administrator@example.com')
  }
  const values = [
    `BOOTSTRAP_EMAIL=${email}`,
    `BOOTSTRAP_PASSWORD=${randomBytes(32).toString('base64url')}`,
    `POSTGRES_PASSWORD=${randomBytes(32).toString('base64url')}`,
    `KEYCLOAK_ADMIN_CLIENT_SECRET=${randomBytes(32).toString('base64url')}`,
    `KEYCLOAK_MASTER_PASSWORD=${randomBytes(32).toString('base64url')}`,
    `PGADMIN_PASSWORD=${randomBytes(32).toString('base64url')}`,
    `SEQ_PASSWORD=${randomBytes(32).toString('base64url')}`,
    `MINIO_ROOT_USER=${randomBytes(15).toString('base64url')}`,
    `MINIO_ROOT_PASSWORD=${randomBytes(32).toString('base64url')}`,
    `MINIO_APP_ACCESS_KEY=${randomBytes(15).toString('base64url')}`,
    `MINIO_APP_SECRET_KEY=${randomBytes(32).toString('base64url')}`,
    'FEATURE_ATTACHMENTS=true',
    'FEATURE_NOTES=true',
    'FEATURE_COMMUNICATIONS=false',
    'COMMUNICATIONS_SMTP_HOST=',
    'COMMUNICATIONS_SMTP_USERNAME=',
    'COMMUNICATIONS_SMTP_PASSWORD=',
    'COMMUNICATIONS_EMAIL_FROM_ADDRESS=',
    'GRAFANA_IMAGE_TAG=0.44.0',
    'GRAFANA_DEFAULT_ADMIN_NAME=admin',
    `GRAFANA_DEFAULT_ADMIN_PASSWORD=Aa1!${randomBytes(32).toString('base64url')}`,
    'GRAFANA_HTTP_HOST_PORT=5190',
    'GRAFANA_OTLP_HTTP_HOST_PORT=5191',
    'GRAFANA_OTLP_GRPC_HOST_PORT=5192',
    'OBSERVABILITY_ENABLED=false',
    'OBSERVABILITY_METRICS_ENABLED=true',
    'OBSERVABILITY_LOGS_ENABLED=false',
    'OBSERVABILITY_LOGS_MINIMUM_LEVEL=Information',
    'OBSERVABILITY_TRACING_ENABLED=true',
    'OBSERVABILITY_TRACING_SAMPLING_RATIO=1.0',
    'OBSERVABILITY_HTTP_CAPTURE_QUERY_STRING=false',
    'OBSERVABILITY_HTTP_CAPTURE_REQUEST_BODY=false',
    'OBSERVABILITY_HTTP_MAX_REQUEST_BODY_BYTES=8192',
    'OBSERVABILITY_OTLP_ENDPOINT=http://grafana:4318',
    'OBSERVABILITY_OTLP_PROTOCOL=HttpProtobuf',
  ]
  await writeFile(path, `${values.join('\n')}\n`, { mode: 0o600, flag: 'wx' })
}
