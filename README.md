# TotalHomeAid

A marketplace where customers describe home-service jobs (measured with AR or typed in) and contractors send quotes.

| Folder | What's in it |
|---|---|
| [`backend/`](backend/) | .NET 10 REST API, PostgreSQL, S3 storage (SeaweedFS locally) and Caddy, run with Docker Compose |
| `mobile/` | Kotlin Multiplatform app for Android and iOS *(coming soon)* |

## Running the backend

```bash
cd backend
cp .env.example .env   # then fill in JWT_SIGNING_KEY, S3_ACCESS_KEY, S3_SECRET_KEY (see comments)
docker compose up -d --build
```

- API: http://localhost (through Caddy)
- Swagger UI: http://localhost/swagger (Development only)
- Endpoint reference: [`backend/API-ENDPOINTS.md`](backend/API-ENDPOINTS.md)
- Screens the API supports: [`backend/SCREENS.md`](backend/SCREENS.md)
