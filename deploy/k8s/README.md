# Ручне розгортання Kubernetes

Команди виконуються з кореня репозиторію. Спершу зберіть образи та завантажте їх у кластер або локальний registry. У цьому репозиторії фізичний проєкт каталогу — `Services/EventCatalog/EventCatalog.Api`; Dockerfile для обов'язкового шляху `Services/Catalog/Catalog.Api/Dockerfile` збирає саме його. `EventCatalog.Api` очікує `ConnectionStrings:EventCatalog` і `JwtSettings:SecretKey`.

```bash
docker build -t catalog-api:v1 -f Services/Catalog/Catalog.Api/Dockerfile .
docker build -t gateway:v1 -f Platform.ApiGateway/Dockerfile .
```

> Проєкти в наявній гілці таргетять .NET 10. За умовою заняття Dockerfile використовує SDK/ASP.NET 8.0; така збірка не сумісна з поточними `net10.0` csproj. Узгодьте target framework з викладачем/оточенням перед реальною збіркою образів; файли проєктів Лаб. 03–09 навмисно не змінювалися.

Перед запуском створіть Secrets поза YAML. Підставте власні значення: секрет БД — повний рядок PostgreSQL для бази `event_catalog`, JWT — той самий ключ щонайменше 32 символи, що використовується Auth/Identity/Gateway. Значення тут лише приклади-плейсхолдери.

```bash
export CATALOG_DB='<рядок підключення до PostgreSQL event_catalog>'
export JWT_SECRET='<власний ключ підпису JWT, щонайменше 32 символи>'
kubectl create secret generic catalog-secrets \
  --from-literal=ConnectionStrings__CatalogDb="$CATALOG_DB" \
  --from-literal=JwtSettings__SecretKey="$JWT_SECRET"
kubectl create secret generic gateway-secrets \
  --from-literal=Jwt__SecretKey="$JWT_SECRET"
```

Поле `ConnectionStrings__CatalogDb` мапиться Deployment-ом у конфігураційний ключ `ConnectionStrings__EventCatalog`, який фактично читає EventCatalog API. `Jwt__SecretKey` мапиться у `JwtSettings__SecretKey`, який читає Gateway. Секрети створюються командою `kubectl create secret` і не зберігаються в репозиторії.

## Порядок розгортання

```bash
kubectl apply -f deploy/k8s/configmap.yaml
kubectl apply -f deploy/k8s/catalog-api-service.yaml
kubectl apply -f deploy/k8s/gateway-service.yaml
kubectl apply -f deploy/k8s/catalog-api-deployment.yaml
kubectl apply -f deploy/k8s/gateway-deployment.yaml
kubectl get pods,services
kubectl port-forward service/gateway 8080:80
curl http://localhost:8080/api/products
kubectl logs deploy/gateway | grep catalog
kubectl rollout restart deploy/gateway
```

Gateway має маршрути `/api/catalog/...` (у наявному YARP немає маршруту `/api/products`). Запит `/api/products` наведено в умові заняття, але для фактичного Gateway використовуйте маршрут каталогу, що є в `Platform.ApiGateway/Program.cs`, наприклад `curl http://localhost:8080/api/catalog/events` після входу/з JWT та налаштування решти сервісів.

`kubectl get secret catalog-secrets -o jsonpath='{.data.ConnectionStrings__CatalogDb}'` показує Base64-представлення поля. Kubernetes Secret за замовчуванням — це Base64-кодування, а не шифрування; обмежуйте RBAC-доступ і налаштуйте encryption at rest для кластера. Не записуйте результат команди у git.

## Демонстрація

Видаліть один pod командою `kubectl delete pod <ім'я-pod>` і покажіть, що Deployment створює заміну. При зупиненій БД readiness `/health/ready` каталогу має повертати помилку: pod залишається Running, але стає NotReady і виключається з endpoint-ів Service; liveness `/health/live` перевіряє лише процес і не перезапускає його через недоступну БД. Для цього сценарію Redis має статус Degraded і не переводить readiness в помилку, оскільки кеш у проєкті опціональний.
