# Практичне заняття №01 — проєктування БД для мікросервісної архітектури

Предметна область: **інтернет-магазин** (3 контексти, 3 незалежні БД, жодних FK між ними).

**Опис домену.** Покупці переглядають каталог товарів, оформлюють і оплачують замовлення та залишають відгуки й обговорюють товари. Система розділена на три автономні сервіси, кожен має власну БД.

| № | Контекст (Bounded Context) | БД | Технологія | Сутності |
|---|---|---|---|---|
| 1 | Замовлення | `OrdersDb` | SQL Server + ADO.NET/Dapper | Customers, Orders, OrderDetails, OrderItems, Products (локальна копія), OrderStatusHistory, PaymentRecords |
| 2 | Каталог | `CatalogDb` | SQL Server + EF Core | Products, ProductDetails, ProductImages, Categories, ProductCategories |
| 3 | Відгуки | `ReviewsDb` | MongoDB | reviews, discussions, discussion_messages, product_ratings |

Агрегати: **Order** = Orders + OrderDetails + OrderItems (+ історія); **Product** = Products + ProductDetails + ProductImages (+ зв'язки з категоріями); **Review** = review + вбудовані comments; **Discussion** = discussions + (reference) discussion_messages.

## Структура репозиторію
```
README.md                    опис домену, розгортання, таблиця дублювання
docs/                        ERD-діаграми, приклади документів MongoDB
db/p1/                       Проєкт №1 (OrdersDb): schema.sql, procedures.sql, seed.sql, tests.sql, security.sql
db/p2/                       Проєкт №2 (CatalogDb): schema.sql, seed.sql, security.sql
db/p3/                       Проєкт №3 (ReviewsDb, MongoDB): collections.js, seed.js, queries.js
Platform.slnx                одне рішення на всю платформу (Лаб. 02)
Platform.AppHost/            оркестрація .NET Aspire (AppHost.cs)
Services/Orders/             мікросервіс «Замовлення» (ADO.NET + Dapper)
  Orders.Api/ Orders.Bll/ Orders.Dal/ Orders.Domain/ Orders.Tests/
Services/Catalog/            мікросервіс «Каталог» (EF Core, Лаб. 03)
  Catalog.Api/ (+Dockerfile) Catalog.Bll/ Catalog.Dal/ (Migrations/) Catalog.Domain/ Catalog.Tests/
Services/Reviews/            мікросервіс «Відгуки» (Clean Architecture + CQRS + MongoDB, Лаб. 04)
  Reviews.Domain/ Reviews.Application/ Reviews.Infrastructure/ Reviews.WebApi/ Reviews.Tests/
```

## Вимоги
SQL Server (Developer/Express/Docker), `sqlcmd`, MongoDB 6+ (локально або Docker), `mongosh`.

Docker (за потреби):
```bash
docker run -d --name mssql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD='Your_strong_Passw0rd' -p 1433:1433 mcr.microsoft.com/mssql/server:2022-latest
docker run -d --name mongo -p 27017:27017 mongo:7
```

## Розгортання з нуля
Параметр `-I` (QUOTED_IDENTIFIER ON) **обов'язковий** — потрібен для фільтрованих індексів.
Для Windows-автентифікації: `-S . -E`; для Docker: `-S localhost -U sa -P "Your_strong_Passw0rd" -C`.

**Проєкт №1 — OrdersDb**
```bash
cd db/p1
sqlcmd -S . -E -I -i schema.sql       # 1) таблиці, зв'язки, обмеження, індекси, view
sqlcmd -S . -E -I -i procedures.sql   # 2) 6 збережуваних процедур + тип OrderItemList
sqlcmd -S . -E -I -i seed.sql         # 3) тестові дані (повторний запуск безпечний)
sqlcmd -S . -E -I -i security.sql     # 4) окремий логін застосунку (найменші привілеї)
sqlcmd -S . -E -I -i tests.sql        # 5) перевірки: CRUD, пагінація, недопустимий перехід статусу
```
**Проєкт №2 — CatalogDb**
```bash
cd db/p2
sqlcmd -S . -E -I -i schema.sql
sqlcmd -S . -E -I -i seed.sql
sqlcmd -S . -E -I -i security.sql     # окремий логін застосунку
```
**Проєкт №3 — ReviewsDb (MongoDB)**
```bash
cd db/p3
mongosh "mongodb://localhost:27017" collections.js   # 1) колекції, JSON Schema-валідація, індекси
mongosh "mongodb://localhost:27017" seed.js          # 2) тестові дані (повторний запуск безпечний)
mongosh "mongodb://localhost:27017" queries.js   # приклади запитів і агрегацій
```
Приклади документів у форматі JSON (Extended JSON): `docs/sample_documents.json`.
## ERD-діаграми
Джерела для dbdiagram.io лежать у `docs/` (`erd-orders.dbml`, `erd-catalog.dbml`): вставте текст на https://dbdiagram.io/d.

**Проєкт №1 (OrdersDb):** ![ERD OrdersDb](docs/erd-orders.png)

**Проєкт №2 (CatalogDb):** ![ERD CatalogDb](docs/erd-catalog.png)

## Типи зв'язків
| БД | 1:1 | 1:N | M:N |
|---|---|---|---|
| OrdersDb | Orders — OrderDetails (PK=FK) | Customers → Orders; Orders → OrderStatusHistory/PaymentRecords | Orders ↔ Products через OrderItems |
| CatalogDb | Products — ProductDetails (PK=FK) | Products → ProductImages | Products ↔ Categories через ProductCategories (AddedAt, IsPrimary) |

## Збережувані процедури OrdersDb
| Процедура | Призначення |
|---|---|
| `usp_CreateCustomer` | CRUD: створення клієнта |
| `usp_CreateOrder` | транзакція: Order + Details + Items (знімок назви/ціни) + історія |
| `usp_GetOrder` | читання замовлення (2 result sets) |
| `usp_GetCustomerOrders` | фільтр за статусом + пагінація |
| `usp_ChangeOrderStatus` | **транзакційна зміна статусу**, UPDLOCK, перевірка переходу, керована помилка 50002, запис історії й оплати |
| `usp_DeleteOrder` | м'яке видалення (лише Submitted/Cancelled) |

Переходи: `Submitted → AwaitingValidation → StockConfirmed → Paid → Shipped`; `Cancelled` — лише до оплати.

## Політика дублювання даних та узгодженості
| Поле | Де зберігається | Джерело (власник) | Політика узгодженості |
|---|---|---|---|
| `OrderItems.ProductName`, `UnitPrice` | OrdersDb | Product (CatalogDb) | знімок на момент оформлення — **не оновлюється** |
| `Products.Name`, `Price`, `Stock` (локальна копія довідника) | OrdersDb | Product (CatalogDb) | оновлюється подіями з Каталогу (eventual consistency, Лаб. 08) |
| `reviews.productName`, `discussions.productName` | ReviewsDb | Product (CatalogDb) | оновлюється подіями з Каталогу |
| `reviews.productId`, `OrderItems.ProductId` | OrdersDb, ReviewsDb | Product (CatalogDb) | лише ідентифікатор, **без FK**; цілісність перевіряє застосунок |
| `reviews.author.userId` | ReviewsDb | Customer (OrdersDb) | лише ідентифікатор, без FK |
| `reviews.author.displayName` | ReviewsDb | Customer (OrdersDb) | копія для читання, оновлюється подією `CustomerRenamed`; у старих відгуках допустимо лишати знімок |
| `product_ratings.*` | ReviewsDb | reviews (той самий контекст) | похідна статистика, перераховується застосунком при зміні відгуку |

## Ключі та конкурентність
- `BIGINT IDENTITY` — для OrdersDb/CatalogDb (послідовна вставка з одного джерела); `Products.Id` в OrdersDb — **не IDENTITY**, Id генерує Каталог.
- MongoDB: `ObjectId` — генерується на клієнті, без координації.
- Аудит: `CreatedAt/By`, `UpdatedAt/By`, `IsDeleted`; `ROWVERSION` — оптимістична конкурентність (процедура приймає `@ExpectedRowVersion`).
- Каскади: `ON DELETE CASCADE` лише для залежних частин агрегату (OrderDetails, OrderItems, ProductImages); `Orders → Customers` — без каскаду.

## Безпека (найменші привілеї)
- `OrdersDb`: логін `orders_app` має лише `SELECT` та `EXECUTE` на схему `dbo` (запис — тільки через збережувані процедури, прямий INSERT/UPDATE/DELETE у таблиці заборонено).
- `CatalogDb`: логін `catalog_app` має `SELECT/INSERT/UPDATE/DELETE` лише у своїй БД, без права змінювати схему; міграції виконує окремий адмін-логін.
- Кожен логін бачить тільки свою базу. Паролі в `security.sql` — тестові, їх треба змінити.

## Версіонування та міграції
- SQL: скрипти зберігаються разом із кодом сервісу і ідемпотентні (`IF NOT EXISTS`, `CREATE OR ALTER`). Для `CatalogDb` у Лаб. 03 схему буде перенесено в EF Core Migrations.
- MongoDB: схема контролюється через JSON Schema Validation (`collections.js`), повторний запуск оновлює валідатор через `collMod`.

## Самоперевірка
1. `SELECT * FROM sys.foreign_keys` у кожній БД — усі FK лише всередині своєї БД.
2. `tests.sql` крок 4: «відвантажити» неоплачене → помилка 50002, а не зміна статусу.
3. `db.reviews.find()` у MongoDB показує документи з різними наборами полів (`photos`, `pros/cons`, `videoUrl`, `author.badge`).
4. Повторний запуск `seed.sql` / `seed.js` не збільшує кількість записів.


---

# Практичне заняття №02 — тришарова архітектура на ADO.NET та Dapper

Мікросервіс **Orders** (Проєкт №1 з Лаб. 01, база `OrdersDb`) реалізовано як вертикаль **DAL → BLL → Web/API**. Сервіс і база запускаються однією командою через **.NET Aspire**; API описано в Swagger.

## Вимоги
- .NET 10 SDK (версія задається в `Directory.Build.props`; для .NET 9 або 8 змініть на `net9.0` / `net8.0`)
- SQL Server з розгорнутою `OrdersDb` (кроки з розділу «Розгортання з нуля» для `db/p1`)
- Docker Desktop — лише якщо запускаєте SQL Server у контейнері (див. нижче)

## Запуск через Aspire (одна команда)
1. Розгорніть `OrdersDb`: `schema.sql`, `procedures.sql`, `seed.sql` з `db/p1`.
2. Перевірте рядок підключення в `Platform.AppHost/appsettings.json` (за замовчуванням `Server=localhost\MSSQLSERVER01`, Windows-автентифікація; змініть на свій екземпляр).
3. Запустіть:
```bash
dotnet run --project Platform.AppHost
```
4. Відкрийте Aspire Dashboard за посиланням з консолі: ресурс `orders-api` має статус **Running**.
5. Відкрийте URL `orders-api` з Dashboard: адреса `/` перенаправляє на **/swagger**.

**SQL Server у контейнері:** у `Platform.AppHost/appsettings.json` поставте `"UseSqlServerContainer": true`. Aspire підніме контейнер `sql` з базою `OrdersDb` (порожньою): застосуйте до неї `db/p1/schema.sql`, `procedures.sql`, `seed.sql` (рядок підключення видно в Dashboard).

Рядок підключення перевизначається змінною оточення `ConnectionStrings__OrdersDb` (так його й передає Aspire).

## Схема рішення
| Проєкт | Призначення |
|---|---|
| `Orders.Api` | контролери (тонкі адаптери), `Program.cs`, глобальний обробник помилок, Swagger |
| `Orders.Bll` | сервіси з бізнес-логікою, DTO, профілі AutoMapper, бізнес-валідація |
| `Orders.Dal` | інтерфейси репозиторіїв (`IGenericRepository<T>`), ADO.NET/Dapper-реалізації, Unit of Work |
| `Orders.Domain` | моделі, доменні винятки, константи статусів |
| `Orders.Tests` | unit-тести (xUnit + NSubstitute) |
| `Platform.AppHost` | оркестрація Aspire |

Залежності: `Api → Bll → Dal`, `Domain` підключають і `Dal`, і `Bll`. Контролер звертається лише до сервісів; SQL є лише в `Orders.Dal`.

## DAL
- **ADO.NET:** `CustomerRepository` (ручні `SqlCommand`, параметри, `await using`) — свідомо не успадковує `IGenericRepository<T>`.
- **Dapper:** `OrderRepository` (multi-mapping `Order + OrderItem`, виклик процедур `usp_CreateOrder` з TVP, `usp_ChangeOrderStatus`, `usp_GetCustomerOrders`, `usp_DeleteOrder`) і `ProductRepository`; спільний CRUD у `BaseDapperRepository<T>`.
- **Безпека запитів:** усі значення передаються лише параметрами; ім'я таблиці в базовому репозиторії — константа з коду.
- **Unit of Work:** `Scoped`; одне `SqlConnection` і одна `SqlTransaction` для всіх репозиторіїв; `Commit`/`Rollback`.
- **Рівень ізоляції:** `ReadCommitted` (за замовчуванням). Вищі рівні (`RepeatableRead`, `Serializable`) зменшують аномалії читання, але збільшують блокування й ризик deadlock. Таймаути: `Connect Timeout=15`, `Command Timeout=30` у рядку підключення.
- **Помилки БД → доменні винятки:** `50001`→`NotFoundException`, `50002/50003/50004/50013`, `2601/2627/547`→`BusinessConflictException`, `50010`→`ValidationException`.

## Транзакційна бізнес-операція: підтвердження замовлення
`POST /api/orders/{id}/confirm` в одній транзакції (UoW): статус `Submitted → AwaitingValidation → StockConfirmed` (процедура перевіряє перехід) і зменшення залишків товарів (`ProductRepository.DecreaseStockAsync`). Якщо товару не вистачає, відкочується й зміна статусу.

## Валідація
1. **API:** атрибути DataAnnotations на DTO (`[Range]`, `[Required]`, `[StringLength]`); некоректний запит повертає 400 ще до сервісу.
2. **BLL:** правила, яким потрібен стан БД (клієнт існує, товар існує, вистачає залишку, унікальність email).

## HTTP-статуси та ProblemDetails
| Статус | Коли |
|---|---|
| 201 Created + `Location` | створення клієнта або замовлення |
| 200 OK | отримання / оновлення |
| 204 No Content | confirm, status, DELETE |
| 400 Bad Request | помилка валідації (DTO або `ValidationException`) |
| 404 Not Found | `NotFoundException` |
| 409 Conflict | `BusinessConflictException`: недопустимий перехід статусу, нестача товару, дублікат |

Усі помилки повертаються у форматі ProblemDetails (глобальний `DomainExceptionHandler` + `AddProblemDetails()`).

## Приклади запитів (змінна `BASE` — адреса `orders-api` з Dashboard)
```bash
BASE=http://localhost:5180

# клієнти
curl -X POST $BASE/api/customers -H "Content-Type: application/json" \
     -d '{"email":"o.brien@example.com","fullName":"Sean O'"'"'Brien"}'
curl $BASE/api/customers?page=1\&pageSize=10

# замовлення
curl -X POST $BASE/api/orders -H "Content-Type: application/json" \
     -d '{"customerId":1,"shippingAddress":"Чернівці, вул. Головна 1","items":[{"productId":1,"units":1},{"productId":2,"units":2}]}'
curl $BASE/api/orders/1
curl "$BASE/api/orders?customerId=1&status=Submitted&page=1&pageSize=10"
curl -X POST $BASE/api/orders/3/confirm                      # 204
curl -X POST $BASE/api/orders/3/confirm                      # 409 ProblemDetails (вже підтверджене)
curl $BASE/api/orders/999999                                 # 404 ProblemDetails
curl -X POST $BASE/api/orders/3/status -H "Content-Type: application/json" -d '{"status":"Shipped"}'   # 409: неоплачене
```

## Перевірка перед здачею
- Ім'я з апострофом (`O'Brien`) зберігається без помилки SQL.
- Замовлення з кількістю більшою за залишок → 409, і нічого не змінюється.
- `confirm` повторно → 409 ProblemDetails; неіснуючий Id → 404 (не 500).
- Dashboard: `orders-api` у статусі Running; `/swagger` відкривається.
- `dotnet test` — тести проходять.

## Тести
```bash
dotnet test Platform.slnx
```
Перевіряють валідність конфігурації AutoMapper, `NotFoundException` для неіснуючого замовлення та відкат транзакції при помилці в другому репозиторії.

## Робота з Git
Гілки: `main` — стабільна, `lab-02` (або `feature/*`) — робота над лабою; зміни зливаються через Pull Request з описом. Повідомлення комітів — змістовні (`Add Orders DAL with Dapper repositories`, `Add confirm order transaction`).


---

# Практичне заняття №03 — тришарова архітектура на Entity Framework Core

Мікросервіс **Catalog** (Проєкт №2 з Лаб. 01) реалізовано на EF Core (Code First): моделі, Fluent API, міграції, три репозиторії з різними способами завантаження даних, пагінація/фільтрація/сортування на рівні SQL, FluentValidation, Serilog і Specification pattern.

> База EF називається **`CatalogEfDb`** (не `CatalogDb`), щоб не конфліктувати з базою, створеною скриптами `db/p2` у Лаб. 01. Схема `CatalogEfDb` створюється міграціями з моделей.

## Вимоги
- .NET 10 SDK, SQL Server, інструмент `dotnet-ef`: `dotnet tool install --global dotnet-ef`

## Міграції (виконуйте з кореня репозиторію)
```bash
# 1) початкова міграція (DbContext у Catalog.Dal, рядок підключення в Catalog.Api)
dotnet ef migrations add InitialCreate --project Services/Catalog/Catalog.Dal --startup-project Services/Catalog/Catalog.Api

# 2) застосувати до бази (також робиться автоматично під час старту Catalog.Api)
dotnet ef database update --project Services/Catalog/Catalog.Dal --startup-project Services/Catalog/Catalog.Api --environment Development

# 3) SQL-скрипт міграцій для перегляду / ручного застосування
dotnet ef migrations script --idempotent --project Services/Catalog/Catalog.Dal --startup-project Services/Catalog/Catalog.Api -o docs/catalog-migration.sql
```
Файли міграції з'являться в `Services/Catalog/Catalog.Dal/Migrations/`. Після застосування в `CatalogEfDb` є таблиці `Products`, `ProductDetails`, `ProductImages`, `Categories`, `ProductCategories` (складений ключ), CHECK-обмеження ціни й залишку та унікальний індекс `Sku`.

## Запуск
```bash
dotnet run --project Platform.AppHost
```
Aspire Dashboard покаже `orders-api` і `catalog-api`. Адреса `/` кожного API перенаправляє на Swagger. Окремо Catalog: `dotnet run --project Services/Catalog/Catalog.Api`.

При старті `Catalog.Api` застосовує міграції (`MigrateAsync`) і виконує ідемпотентний програмний сідінг (`DbInitializer`, лише якщо товарів ще немає). Сідінг вимикається в Production або налаштуванням `Seeding:Enabled=false`; міграції при старті — `Database:MigrateOnStartup=false`. Довідник категорій сідиться статично (`HasData`) у міграції.

Docker-образ API: `docker build -f Services/Catalog/Catalog.Api/Dockerfile -t catalog-api .` (з кореня; рядок підключення — змінною `ConnectionStrings__CatalogDb`).

## Модель і Fluent API
| Сутність | Зв'язок |
|---|---|
| `Product` ↔ `ProductDetail` | 1:1 (PK = FK) |
| `Product` → `ProductImage` | 1:N (каскадне видалення) |
| `Product` ↔ `Category` | M:N через явну `ProductCategory` (складений ключ, власні поля `AddedAt`, `IsPrimary`) |

Кожна сутність має окремий `IEntityTypeConfiguration<T>` (`Catalog.Dal/Configurations`); усі підключаються однією строкою `ApplyConfigurationsFromAssembly`. Бізнес-правила — у методах сутності (`Product`: ціна > 0 у конструкторі, `ChangePrice`, `AddStock`, `RemoveStock`), а не у відкритих setter-ах. Оптимістична конкурентність: `RowVersion`.

## Репозиторії та Unit of Work
- `GenericRepository<T, TKey>` на `DbSet<T>` (асинхронні Add/GetById/GetAll, синхронні `Update`/`Delete`, `SaveChangesAsync`).
- `ProductRepository` — **Eager Loading** (`GetWithDetailsAsync`: `Include`/`ThenInclude`, один запит).
- `CategoryRepository` — **Explicit Loading** (`GetWithProductsAsync`: категорія + окремий запит `Collection(...).Query().Include(...).LoadAsync()`, два запити).
- `ProductCategoryRepository` — **LINQ to Entities** через проміжну сутність (`GetRecentlyAddedAsync` за `AddedAt`).
- `UnitOfWork` з єдиним `SaveChangesAsync()`: усі зміни операції потрапляють у БД однією транзакцією.

Щоб побачити в логу SQL (1 запит для eager, 2 для explicit), викличте `GET /api/products/1/details` і `GET /api/categories/1`: Serilog пише команди EF Core рівнем Information.

## Пагінація, фільтрація, сортування (на рівні SQL)
`GET /api/products?page=2&pageSize=5&search=ноут&minPrice=100&maxPrice=50000&sortBy=price&sortDir=desc`

Відповідь: `items`, `totalCount`, `page`, `pageSize`, `totalPages`, `hasNext`, `hasPrevious` (у тілі) і заголовки `X-Total-Count`, `X-Page`, `X-Page-Size`. Фільтр, `ORDER BY`, `OFFSET/FETCH` та `COUNT` виконує SQL Server; `pageSize` обмежений 100.

## Specification pattern
Критерії винесено в `Catalog.Bll/Specifications` (`Ardalis.Specification`): `ProductsFilterSpec` (фільтр + сортування лише за дозволеними полями + Skip/Take), `ProductsCountSpec` (ті самі критерії без пагінації для `totalCount`) і `LowStockProductsSpec` (інші критерії, `GET /api/products/low-stock`). Репозиторій лише викликає `WithSpecification(spec)`; специфікації тестуються без БД.

## Валідація
- **DataAnnotations** (на DTO): наприклад `[Required]`, `[StringLength]` для `Name`.
- **FluentValidation** (`Catalog.Bll/Validators`, виклик явно через `IValidator<T>` в контролері): формат SKU, ціна, кількість, параметри списку. Правила не дублюються.
- Помилки повертаються як `ValidationProblemDetails` (400) з переліком по полях.

## Помилки та логування
Глобальний `DomainExceptionHandler` (ProblemDetails): `EntityNotFoundException` → 404, `ValidationException` → 400, `ConflictException`/`DomainException`/`DbUpdateConcurrencyException`/дублікат ключа → 409, інше → 500 (деталі лише в Development). Виняток логується один раз — в обробнику.

Serilog: структуровані логи, властивості `CorrelationId`, `UserId`, `RequestPath`; sink — Console; рівні в `appsettings.json` (`Serilog:MinimumLevel`).

## Приклади запитів
```bash
BASE=http://localhost:5280
curl "$BASE/api/products?page=1&pageSize=5&sortBy=price&sortDir=desc"
curl $BASE/api/products/1/details                 # Eager Loading
curl $BASE/api/categories/3                       # Explicit Loading
curl "$BASE/api/categories/Периферія/recent"      # M:N через AddedAt
curl -X POST $BASE/api/products -H "Content-Type: application/json" \
     -d '{"name":"USB-хаб","sku":"HUB-4","price":599}'          # 201 + Location
curl -X POST $BASE/api/products -H "Content-Type: application/json" \
     -d '{"name":"USB-хаб","sku":"HUB-4","price":599}'          # 409 (повторний SKU)
curl -X POST $BASE/api/products -H "Content-Type: application/json" \
     -d '{"name":"","sku":"hub","price":0}'                     # 400 з помилками по полях
curl $BASE/api/products/999999                    # 404 ProblemDetails
curl -X POST $BASE/api/products/1/stock/remove -H "Content-Type: application/json" -d '{"quantity":9999}'   # 409
```

## Перевірка перед здачею
- У лозі eager-репозиторій виконує один SQL-запит, explicit — два.
- POST з порожнім `name` → 400 з переліком помилок по полях (не 500).
- Повторний SKU → 409; неіснуючий Id → 404 (ProblemDetails).
- `page=2&pageSize=5` повертає `totalCount` = кількість усіх записів у БД.
- Повторний запуск застосунку не дублює seed-дані.
- `dotnet test Platform.slnx`.

## Політика дублювання (доповнення)
| Поле | Де зберігається | Джерело | Політика |
|---|---|---|---|
| `Products.Name`, `Price`, `AvailableStock` | `CatalogEfDb` (Catalog) | Catalog — власник | змінюються лише через API каталогу |
| `Products.Name`, `Price`, `Stock` (локальна копія) | `OrdersDb` | Catalog | оновлюється подіями з Каталогу (Лаб. 08) |


---

# Практичне заняття №04 — Clean Architecture, CQRS, MediatR і MongoDB

Мікросервіс **Reviews** (Проєкт №3 з Лаб. 01, база `ReviewsDb`, колекція `reviews`) реалізовано за Clean Architecture: чотири шари, команди й запити MediatR, наскрізна валідація через Pipeline Behaviors, MongoDB з BSON-мапінгом без атрибутів у домені.

## Шари й залежності
```
Reviews.WebApi ──► Reviews.Application ──► Reviews.Domain
      │                    ▲
      └──► Reviews.Infrastructure ──► (Application, Domain)
```
| Шар | Вміст |
|---|---|
| `Reviews.Domain` | `BaseEntity`, `ValueObject`, `Review`, `Comment`, `Author`, `DomainException`, `IReviewRepository`. Єдина залежність — пакет `MongoDB.Bson` (лише тип `ObjectId`), **жодних посилань на інші проєкти** |
| `Reviews.Application` | команди й запити MediatR, обробники, валідатори, behaviors, `IReviewQueries`, `ReviewProfile` (AutoMapper). Залежить лише від Domain |
| `Reviews.Infrastructure` | `MongoDbContext`, `MongoMappings` (`BsonClassMap`), `ReviewRepository`, `ReviewQueries`, індекси, сідінг, health check. Реалізує інтерфейси внутрішніх шарів |
| `Reviews.WebApi` | `ApiController` (ISender), `ReviewsController`, `Program.cs`, глобальний обробник помилок |

## Запуск
Потрібна MongoDB (локально на `localhost:27017` або в Docker: `docker run -d --name mongo -p 27017:27017 mongo:7`).
```bash
dotnet run --project Platform.AppHost                      # усі сервіси, у Dashboard є reviews-api
dotnet run --project Services/Reviews/Reviews.WebApi       # лише Reviews
```
Swagger: адреса `reviews-api` з Dashboard (або http://localhost:5380). Health check: `/health`.

Налаштування в `Reviews.WebApi/appsettings.json`: `MongoDb:ConnectionString`, `MongoDb:DatabaseName` (параметри пулу й таймаутів — у рядку підключення: `maxPoolSize`, `serverSelectionTimeoutMS`), `Seeding:Enabled`, `LuckyPenny:LicenseKey` (безкоштовний Community-ключ MediatR/AutoMapper з automapper.io; без нього працює з повідомленням у лозі). Через Aspire рядок підключення передається змінною `ConnectionStrings__ReviewsDb` і має пріоритет.

При старті сервіс **автоматично** створює індекси (`IndexCreationService`) і виконує ідемпотентний сідінг (`ReviewSeeder`: нічого не додає, якщо колекція не порожня; вимикається в Production або `Seeding:Enabled=false`). Колекція `reviews` спільна з Лаб. 01: якщо вона вже наповнена скриптом `db/p3/seed.js`, сервіс працює з тими самими документами.

## CQRS (MediatR)
| Тип | Операція | Обробник |
|---|---|---|
| Command | `CreateReviewCommand`, `UpdateReviewCommand`, `DeleteReviewCommand`, `AddCommentCommand` | працюють через `IReviewRepository` |
| Query | `GetReviewByIdQuery`, `GetReviewsListQuery`, `GetReviewsCursorQuery` | працюють через `IReviewQueries` (aggregation pipeline з проєкцією у `ReviewDto`) |

Жоден контролер чи обробник не звертається до `IMongoCollection` напряму. Пагінація (`skip/limit`), фільтр (`$match`), повнотекстовий пошук (`$text`) і підрахунок виконуються в MongoDB. Курсорна пагінація — `GET /api/reviews/cursor?productId=1&after=<nextCursor>`.

## Pipeline Behaviors
Порядок реєстрації = порядок виконання: `LoggingBehavior` (зовнішній) → `ValidationBehavior` → `PerformanceBehavior` (біля обробника) → обробник.
- `ValidationBehavior` виконує всі `IValidator<TRequest>`, збирає всі помилки й кидає `ValidationException` — обробник **не викликається**.
- Валідатори перевіряють, зокрема, коректність `ObjectId` (`ObjectId.TryParse`) і через асинхронне правило з запитом до MongoDB — що автор ще не залишав відгук на цей товар.
- `PerformanceBehavior` попереджає в лозі про операції довші за 500 мс.

## MongoDB
- **BSON-мапінг** — `BsonClassMap` в Infrastructure; домен без атрибутів. Приватні поля `_comments`, `_photos` мапляться на `comments`, `photos`; незмінні Value Objects створюються через конструктор (`MapCreator`). Імена полів — camelCase, як у Лаб. 01.
- **Optimistic concurrency:** поле `version`; `UpdateAsync` застосовує зміни лише до документа з очікуваною версією (`UpdateOne` з `$set` + `$inc`, тож додаткові поля гнучкої схеми не затираються). Заголовки: `GET` повертає `ETag: "<версія>"`, `PUT`/`POST comments` приймають `If-Match: "<версія>"`; застарілу версію відхиляє 409.
- **Індекси** (`IndexCreationService`): складений `{productId:1, createdAt:-1}`, text `{text, productName}`, унікальний `{productId:1, author.userId:1}` (один відгук від автора на товар).

## Помилки (ProblemDetails)
| Виняток | HTTP |
|---|---|
| `NotFoundException` | 404 |
| `ValidationException` (FluentValidation) | 400 (ValidationProblemDetails, усі помилки по полях) |
| `DomainException` | 400 |
| `ConflictException` (у т. ч. конфлікт версій) | 409 |
| `MongoWriteException` DuplicateKey | 409 (інші помилки запису — 400) |
| `MongoConnectionException`, `TimeoutException` | 503 |
| решта | 500 (деталі лише в Development) |

## Приклади запитів
```bash
BASE=http://localhost:5380
curl "$BASE/api/reviews?productId=1&page=1&pageSize=5"
curl "$BASE/api/reviews?search=екран"                          # text-індекс
curl "$BASE/api/reviews/cursor?productId=1&pageSize=2"        # курсорна пагінація
curl -i $BASE/api/reviews/<id>                                 # ETag: "0"
curl -X POST $BASE/api/reviews -H "Content-Type: application/json" \
     -d '{"productId":3,"productName":"Клавіатура K550","authorId":"u-50","authorName":"Тест","rating":5,"text":"Ок"}'   # 201 + Location
curl -X POST $BASE/api/reviews -H "Content-Type: application/json" \
     -d '{"productId":3,"productName":"Клавіатура K550","authorId":"u-50","authorName":"Тест","rating":5,"text":"Ок"}'   # 400/409: дублікат
curl -X POST $BASE/api/reviews -H "Content-Type: application/json" \
     -d '{"productId":3,"productName":"X","authorId":"u-51","authorName":"Тест","rating":10,"text":"x"}'                # 400, обробник не викликається
curl -X PUT $BASE/api/reviews/<id> -H "Content-Type: application/json" -H 'If-Match: "0"' -d '{"rating":4,"text":"Оновлено"}'   # 200, ETag "1"
curl -X PUT $BASE/api/reviews/<id> -H "Content-Type: application/json" -H 'If-Match: "0"' -d '{"rating":3,"text":"Застаріла версія"}'  # 409
curl $BASE/api/reviews/000000000000000000000000                # 404
```

## Перевірка перед здачею
- `Reviews.Domain.csproj` не має `ProjectReference`.
- Команда з `rating: 10` → 400, а в лозі `LoggingBehavior` після «Handling …» немає запису про виконання обробника (лише «did not complete»).
- У Compass / `mongosh`: `db.reviews.find()` — камелкейс, вкладені `author` і `comments`, без `_comments`; `db.reviews.getIndexes()` — складений, text і унікальний індекси.
- Повторний відгук того ж автора на той самий товар — 400/409; повторний запуск не дублює seed.
- `dotnet test Platform.slnx`.

## Політика дублювання (доповнення)
| Поле | Де зберігається | Джерело | Політика |
|---|---|---|---|
| `reviews.productId` | `ReviewsDb` | Catalog | лише ідентифікатор, без FK |
| `reviews.productName` | `ReviewsDb` | Catalog | денормалізовано для читання; оновлюється подіями з Каталогу (Лаб. 08) |
| `reviews.author.userId`, `displayName` | `ReviewsDb` | Orders (Customers) | ідентифікатор і знімок імені на момент відгуку |

## Платформа (Лаб. 05–07)

### Запуск

Потрібні .NET 10 SDK і Docker із запущеним SQL Server, MongoDB та Redis контейнерами.

```powershell
dotnet user-secrets set "Parameters:sql-password" "<сильний-пароль>" --project Platform.AppHost
dotnet run --project Platform.AppHost
```

AppHost піднімає три бази з постійними томами, усі сервіси, агрегатор і Gateway. Зовнішній клієнт ходить через Gateway; шляхи `/api/orders`, `/api/catalog`, `/api/reviews` проксійовані до сервісів, `/api/overview/products/{id}` повертає gRPC-зведення товару. Додайте `?orderId=123`, щоб включити замовлення. Для порівняння HTTP доступний `/api/overview-http/products/{id}`. Dashboard Aspire показує логи, трейси, метрики й стан ресурсів.

OrdersDb потребує одноразового застосування `db/p1/schema.sql`, `procedures.sql` і `seed.sql`; CatalogDb виконує EF-міграції під час запуску; ReviewsDb створює індекси й тестові документи автоматично.

### Кеш і gRPC

Каталог і відгуки використовують L1 `IMemoryCache` з обмеженням 10 000 записів та L2 Redis. Недоступний Redis не зупиняє читання з БД. Успішні записи скидають відповідний ключ кешу; кеш агрегатора має TTL 30 секунд, локальна копія — 20 секунд.

Агрегатор викликає gRPC-клієнтів паралельно через `Task.WhenAll`. Каталог і замовлення — критичні залежності, повторюються до двох разів для `Unavailable`, `ResourceExhausted` і `DeadlineExceeded`; відгуки некритичні й повертаються з попередженням після першої невдачі. Кожен виклик обмежено п'ятьма секундами. `X-Correlation-Id` переноситься в gRPC metadata.

### Resilience та сигнали

| Клієнт | Retry | Circuit breaker | Таймаут | Причина |
|---|---|---|---|---|
| HTTP-клієнти платформи | 2 спроби, exponential backoff із jitter | 10 збоїв у вікні 30 с; пауза 10 с | 5 с на спробу, 15 с загалом | Захист від коротких мережевих збоїв |
| gRPC Orders і Catalog | 2 повтори статусів `Unavailable`, `ResourceExhausted`, `DeadlineExceeded` | Спільний стандартний HTTP resilience handler | 5 с на виклик | Дані потрібні для критичного сценарію замовлення |
| gRPC Reviews | без повтору | Спільний стандартний HTTP resilience handler | 5 с на виклик | Відгуки можуть бути відсутні в частковій відповіді |

`/health/live` перевіряє процес; `/health/ready` показує деталі кожної залежності. SQL Server і MongoDB роблять сервіс Not Healthy при недоступності, Redis дає `Degraded` і активує fallback. Aggregator перевіряє залежності gRPC Health Checking Protocol.

Власні метрики замовлень: `orders.created`, `orders.operation.duration`, `orders.operations.in_flight`. Метрики кешу: `cache.hits`, `cache.misses`, `cache.operation.duration` із низькокардинальними тегами. OTLP-експорт автоматично налаштовується Aspire.
