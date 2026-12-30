# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 🚨 REGLA CRÍTICA: NO COMMIT/PUSH SIN CONSENTIMIENTO 🚨

**POR NINGÚN MOTIVO hagas `git commit` o `git push` sin mi consentimiento explícito.**

- ❌ NUNCA ejecutar `git commit` automáticamente
- ❌ NUNCA ejecutar `git push` sin que yo lo pida
- ✅ Siempre preguntar antes de hacer commit
- ✅ Mostrar los cambios pendientes y esperar aprobación

## Project Overview

This is a **Bizuit Backend Plugin** template - a .NET 9.0/10.0 plugin system for extending Bizuit Backend Host. Plugins are dynamically loaded DLLs that provide REST API endpoints with built-in authentication and SQL injection protection via `SafeQueryBuilder`.

**This is a TEMPLATE project** - when creating a new plugin:
1. Copy this entire folder
2. Rename `MyPlugin` → `YourPluginName` throughout
3. Update `plugin.json` with your plugin metadata
4. Choose a table prefix (e.g., `YP_` for YourPlugin)

### Tech Stack
- **.NET 9.0 / 10.0** with C# (nullable enabled, implicit usings) — change `TargetFramework` in .csproj to switch
- **Bizuit.Backend.Core** (v1.0.1) - Core plugin framework with SafeQueryBuilder
- **SQL Server** - Database layer with parameterized queries
- **Minimal APIs** - Endpoint routing with ASP.NET Core
- **xUnit** - Unit testing framework

## Architecture

### Plugin System Architecture

```
IBackendPlugin (interface)
  └── MyPluginPlugin (entry point)
      ├── ConfigureServices() - DI registration
      ├── ConfigureEndpoints() - Route mapping
      └── OnUnloading() - Cleanup hook
```

All plugins implement `IBackendPlugin` and are loaded by the Backend Host at runtime. The plugin lifecycle:
1. **Load**: Host discovers plugin from ZIP package
2. **Configure Services**: DI registration with connection string injection
3. **Configure Endpoints**: Route registration with auth policies
4. **Runtime**: Host handles authentication and roles; transactions are up to each service
5. **Unload**: Cleanup via `OnUnloading()` hook

### Feature-Based Organization

Each feature follows a consistent pattern in `src/MyPlugin/Features/`:

```
Features/
├── Items/          # Public CRUD (no auth)
├── Products/       # Protected CRUD (auth + roles)
└── AuditLogs/      # Fire-and-forget (no transaction)

Feature Structure:
FeatureName/
├── Models/FeatureName.cs        # Entity + DTOs
├── FeatureNameRepository.cs     # Data access (SafeQueryBuilder)
├── FeatureNameService.cs        # Business logic (if transactions)
└── FeatureNameEndpoints.cs      # HTTP routes (Minimal APIs)
```

**Key Pattern**: Features with business logic, or with more than one write per operation, use a Service layer: that is where the transaction is opened. Features with a single write can call repositories directly from endpoints.

**CRITICAL RULE - Orchestration Services:**
Orchestration services (services that coordinate multiple features) **MUST call other Services, NOT Repositories directly**.

### Orchestrator Responsibilities

**What Orchestrators SHOULD do:**
1. ✅ Map/transform data from frontend DTOs to Service DTOs
2. ✅ Parse dates, convert types (string → int, string → DateTime)
3. ✅ Resolve missing data (e.g., get related IDs from other entities)
4. ✅ Call Services (which contain validations)
5. ✅ Coordinate external integrations (BPM, APIs)

**What Orchestrators MUST NOT do:**
1. ❌ Call Repositories directly (except for internal feature helpers)
2. ❌ Implement business validations (belongs in Services)
3. ❌ Check for duplicates (belongs in Services)
4. ❌ Manually insert related entities (use Service that handles it)

### Example: Orchestration Service Pattern

✅ **CORRECT Architecture:**
```csharp
public class SomeOrchestrationService
{
    // Services from external features
    private readonly FeatureAService _featureAService;
    private readonly FeatureBService _featureBService;

    // Services from own feature (internal methods allowed)
    private readonly OwnFeatureService _ownService;

    // Helpers
    private readonly ValidationHelper _validationHelper;

    public async Task ProcessAsync(ProcessRequest request, ...)
    {
        // 1. Prepare data (mapping, parsing)
        var resolvedId = await _validationHelper.ResolveIdAsync(...);
        var parsedDate = DateTime.Parse(request.DateString);

        // 2. Map to Service DTO
        var serviceRequest = new CreateFeatureARequest
        {
            Id = resolvedId,
            Date = parsedDate,
            Amount = request.Amount
        };

        // 3. Call Service (includes ALL validations + duplicate checks)
        await _featureAService.CreateAsync(serviceRequest, userId);

        // 4. Same for other features - map and call service
        var featureBRequest = new CreateFeatureBRequest { ... };
        await _featureBService.CreateAsync(userId, featureBRequest);
    }
}
```

✅ **Services contain cross-feature validations:**
```csharp
// FeatureAService.CreateAsync()
public async Task<int> CreateAsync(CreateFeatureARequest request, int userId)
{
    // Validate business rules
    if (request.Amount <= 0)
        throw new ArgumentException("...");

    if (request.Date < DateTime.Today)
        throw new ArgumentException("...");

    // Check for duplicates
    var exists = await _repository.ExistsAsync(request.Id);
    if (exists)
        throw new InvalidOperationException("Already exists");

    // Check cross-feature validations
    var conflictExists = await _featureBRepository.HasConflictAsync(request.Id);
    if (conflictExists)
        throw new InvalidOperationException("Conflict exists");

    return await _repository.CreateAsync(request, userId);
}
```

❌ **INCORRECT - Orchestrator with validations:**
```csharp
public class BadOrchestrationService
{
    private readonly FeatureARepository _featureARepo;  // ❌
    private readonly FeatureBRepository _featureBRepo;  // ❌

    public async Task ProcessAsync(...)
    {
        // ❌ Duplicate check in orchestrator
        var exists = await _featureARepo.ExistsAsync(...);
        if (exists) throw new Exception("...");

        // ❌ Direct repo insert (skips Service validations)
        await _featureARepo.InsertAsync(...);

        // ❌ Manual related entity insertion (duplicates Service logic)
        var id = await _featureBRepo.InsertAsync(...);
        foreach (var item in items)
        {
            await _featureBRepo.InsertItemAsync(...);
        }
    }
}
```

**Why This Matters:**
- ✅ Services are the **single source of truth** for business rules
- ✅ Cross-feature validations live in Services
- ✅ If validation logic changes, only Services need updating
- ✅ Tests can validate Services independently
- ✅ Orchestrator remains thin - just coordination

### SafeQueryBuilder - Critical Security Pattern

**ALL database operations MUST use SafeQueryBuilder** - it's impossible to have SQL injection when used correctly:

```csharp
// Repository pattern inheriting SafeRepository<T>
public class ItemsRepository : SafeRepository<Item>
{
    protected override string TableName => "Items";

    // Query with filters - all values are parameterized
    public async Task<IEnumerable<Item>> SearchAsync(string? name)
    {
        var query = Query();
        if (!string.IsNullOrEmpty(name))
        {
            query.WhereLike("Name", name);  // Parameterized: WHERE Name LIKE @p0
        }
        return await ExecuteAsync(query);
    }

    // Insert with IDENTITY return
    public async Task<int> CreateAsync(CreateItemRequest request)
    {
        var insert = Insert()
            .Set("Name", request.Name)
            .Set("Price", request.Price);
        return await ExecuteWithIdentityAsync(insert);
    }
}
```

**Never** construct raw SQL strings with concatenation. Always use `Query()`, `Insert()`, `Update()`, `Delete()` builders.

### Authentication & Authorization System

**IMPORTANT: BizuitUserContext Enhancement Required**

The default `Bizuit.Backend.Core` NuGet package (v1.0.1) does **not** include the `Roles` property on `BizuitUserContext`. This project uses a **project reference** to the enhanced version from the `backend-host/src/Bizuit.Backend.Core/` directory which adds:

```csharp
// Enhanced BizuitUserContext with role support
public List<string> Roles { get; set; } = new();

public bool HasRole(string role)
public bool HasAnyRole(params string[] roles)
public bool HasAllRoles(params string[] roles)
```

**MyPlugin.csproj references the enhanced version via ProjectReference**:
```xml
<ProjectReference Include="../../backend-host/src/Bizuit.Backend.Core/Bizuit.Backend.Core.csproj" />
```

#### Admin-Configurable Role Authorization

**This plugin uses Backend Host's database-driven role configuration system**. Developers specify default roles in code, Backend Host auto-populates the database, and administrators can modify them without touching code.

**Developer Workflow** (what you do in code):

```csharp
// Developer specifies default roles that should be enforced
// Replace {PluginName}Admins with your plugin's admin role (e.g., MyPluginAdmins)
const string readAndCreateRoles = "Administrators,BizuitAdmins,{PluginName}Admins,Gestores";
const string modifyRoles = "Administrators,BizuitAdmins,{PluginName}Admins";

endpoints.MapGet("feature", GetAll)
    .RequireAuthorization(readAndCreateRoles);  // Default roles specified

endpoints.MapDelete("feature/{id:int}", Delete)
    .RequireAuthorization(modifyRoles);  // Different roles for sensitive operations
```

**Backend Host Workflow** (automatic when plugin is installed):

1. **Plugin Upload**: Admin uploads plugin ZIP to Backend Host
2. **Auto-Discovery**: Backend Host loads plugin and calls `ConfigureEndpoints()`
3. **Role Extraction**: System reads `.RequireAuthorization(roles)` from each endpoint
4. **Auto-Population**: **Backend Host should automatically INSERT into `BackendPluginEndpointRoles` table**
   - Uses roles specified by developer as defaults
   - Creates one row per endpoint with its configured roles
5. **Runtime Enforcement**: Backend Host checks table and enforces roles

**Admin Modification Workflow** (optional, after installation):

Administrators can modify roles via admin panel or SQL without touching plugin code:

```sql
-- Example: Add "CustomRole" to GET endpoints
UPDATE BackendPluginEndpointRoles
SET AllowedRoles = AllowedRoles + ',CustomRole',
    UpdatedAt = GETUTCDATE(),
    UpdatedBy = 'admin-user'
WHERE PluginId = @PluginId AND HttpMethod = 'GET';
```

**How It Works at Runtime**:
   - Every request → Backend Host checks `BackendPluginEndpointRoles` table
   - If admin modified roles → uses database-configured roles
   - If not modified → uses developer's default roles (auto-populated on install)
   - Changes apply **immediately without plugin reload**

**Role Auto-Population** (✅ implemented in Backend Host):

The Backend Host **automatically populates** the `BackendPluginEndpointRoles` table when a plugin is installed:

1. Plugin uploaded and loaded by Backend Host
2. `PluginManager.LoadPluginAsync()` calls `plugin.ConfigureEndpoints()`
3. Roles specified via `.RequireAuthorization(roles)` are captured
4. After `FinalizeEndpoints()`, system auto-inserts into `BackendPluginEndpointRoles`
5. **Only inserts if NOT exists** - preserves admin modifications on plugin reload

**Plugin Code Pattern** (simplified, no hardcoded roles):

```csharp
// Plugin handler - just business logic, no role checking
private static async Task<IResult> GetAll(FeatureService service, BizuitUserContext user)
{
    // Backend Host already validated authentication and roles
    var items = await service.GetAllAsync();
    return Results.Ok(items);
}
```

**Why This Architecture?**:
- ✅ Administrators can adjust permissions without developer involvement
- ✅ Role changes apply immediately (no plugin reload or code deployment)
- ✅ Centralized role management across all plugins
- ✅ Audit trail of role changes (UpdatedAt, UpdatedBy columns)
- ✅ Environment-specific roles (dev, staging, prod can have different configs)

### Transaction Management

**There are no automatic transactions.** Every repository write opens its own connection and commits on its own, whatever the HTTP method. If the second write fails, the first one stays saved, even when the endpoint answers with an error.

**Two or more writes in one operation: wrap them in the service.**

```csharp
// using System.Transactions;
using var scope = new TransactionScope(
    TransactionScopeOption.Required,
    new TransactionOptions
    {
        IsolationLevel = IsolationLevel.ReadCommitted,
        Timeout = TransactionManager.DefaultTimeout
    },
    TransactionScopeAsyncFlowOption.Enabled);

await _headerRepository.CreateAsync(header);
await _detailRepository.CreateAsync(detail);

scope.Complete();   // without this line, everything is rolled back
```

- HTTP calls, emails and any other external system go **outside** the scope.
- Keep one connection open at a time inside the scope: two at once turn it into a distributed transaction.
- With `BeginTransaction()`, only the commands that receive that connection **and** that transaction are covered. A regular `SafeRepository` method opens its own connection, so it is not.
- Test it against a real SQL Server: make the last write fail and check that nothing was saved.
- `.NoTransaction()` does not change what a repository saves.

## Development Commands

### Local Development (DevHost)

The DevHost provides a standalone server for testing with **real Dashboard-DB authentication** (the same model as the production Backend Host — no mocks):

```bash
# Start development server (http://localhost:5001 + Swagger UI)
npm run dev

# Hot reload during development
npm run watch
```

**Windows Users**:
The npm scripts use Linux/macOS syntax and won't work on Windows. Use the provided `.bat` files instead:

```bash
# Start development server on Windows
./dev.bat

# Hot reload on Windows
./watch.bat
```

These `.bat` files are Windows-specific alternatives to `npm run dev` and `npm run watch`.

#### Authentication (real, against the Dashboard DB)

DevHost does **not** use mocks. It runs a `DevHostBearer` authentication handler
(`DevHostBearerAuthenticationHandler`) that authenticates exactly like the production
Backend Host:

- The Bearer token can be **either** an encrypted real Dashboard token (decrypted by
  `DashboardTokenService`) **or** a plain username (e.g. `admin`).
- Roles are **fetched from the Dashboard DB** (`Users` / `UserRoles` / `Roles` /
  `UserRoleSettings` / `UserRoleSettingsDefinition` tables) via `DashboardUserService` — they
  are the user's **real** roles, not hardcoded values.
- The `Dashboard` connection string is **REQUIRED**. If it is missing, DevHost throws at
  startup: `InvalidOperationException: "Dashboard connection string is required. DevHost needs
  Dashboard DB to fetch user roles."`.

**Testing with curl** (use a username that exists in the Dashboard DB; its real roles are
loaded from the DB):
```bash
# No auth → 403
curl -X GET 'http://localhost:5001/api/items'

# Authenticate as a real Dashboard user
curl -X GET 'http://localhost:5001/api/items' -H 'Authorization: Bearer admin'

# A user lacking the required role on a protected endpoint → 403
curl -X DELETE 'http://localhost:5001/api/products/1' -H 'Authorization: Bearer someuser'
```

**Swagger UI**: click "Authorize" and enter a username that exists in the Dashboard DB; its
real roles are loaded from the database.

**Differences from the Backend Host**:
- Transactions are not a difference: neither one groups repository writes for you (see Transaction Management).
- Everything else (token decryption, role/RoleSettings lookup against the Dashboard DB)
  mirrors production.

#### DevHost configuration (`appsettings.json` / `appsettings.Development.json`)

Copy the example and fill in your values (`appsettings.Development.json` is gitignored):
```bash
cp src/DevHost/appsettings.Development.json.example src/DevHost/appsettings.Development.json
```
```json
{
  "ConnectionStrings": {
    "Default":   "Server=...;Database=YourPluginDB;...;TrustServerCertificate=True",
    "Dashboard": "Server=...;Database=YourDashboardDB;...;TrustServerCertificate=True"
  },
  "System": {
    "DashboardApiUrl": "https://YOUR_DASHBOARD/YOUR_TENANT_API/api",
    "TenantId": "default"
  },
  "DevHost": { "EnableSqlLogging": true }
}
```
- `ConnectionStrings:Default` → your plugin's data DB (Items / Products / …).
- `ConnectionStrings:Dashboard` → BIZUIT Dashboard DB, **required** for auth (roles / RoleSettings).
- `System:DashboardApiUrl` / `System:TenantId` → injected by the Backend Host in production; set
  them here for local dev. Custom plugin settings can also live here and are read via
  `IConfiguration` (e.g. `configuration["AzureStorageUrl"]`).

### Building and Testing

```bash
# Build entire solution (plugin + tests + devhost)
dotnet build

# Run all unit tests (xUnit)
dotnet test

# Run tests with details
dotnet test --verbosity normal

# Run specific test class
dotnet test --filter "FullyQualifiedName~FeatureServiceTests"
```

### Database Setup

#### Installing sqlcmd (Windows)

The `sqlcmd` tool is required for database operations and is not pre-installed on Windows:

```bash
# Install using winget (Windows Package Manager)
winget install Microsoft.SqlCmd --accept-source-agreements --accept-package-agreements
```

After installation, `sqlcmd.exe` will be located at `C:\Program Files\sqlcmd\sqlcmd.exe`.

#### Quick Database Access Scripts

Two helper scripts can be created in the project root for easier database access:

**query.bat** - Execute SQL queries directly:
```bash
query.bat "SELECT * FROM {PREFIX}_TableName"
query.bat "SELECT COUNT(*) FROM {PREFIX}_TableName WHERE Status = 'Active'"
```

**run-sql.bat** - Execute SQL script files:
```bash
run-sql.bat database\setup-database.sql
run-sql.bat database\001_CreateTable.sql
```

Both scripts should use the connection string from `src/DevHost/appsettings.json`.

#### Running Database Migrations

Before running the plugin, create tables using scripts in `database/`:

```bash
# Recommended: Use consolidated script
run-sql.bat database\setup-database.sql

# Or: Execute individual migration scripts in order
run-sql.bat database\001_CreateTable.sql

# Or: Use sqlcmd directly (macOS/Linux)
sqlcmd -S <server> -d <database> -U <user> -P <password> -C \
  -i database/setup-database.sql
```

All scripts are idempotent (`IF NOT EXISTS`) - safe to run multiple times.

### Database Schema Discovery

To inspect existing table structures when creating features for existing tables:

```bash
# Get table structure (columns, types, nullable)
sqlcmd -S <server> -d <database> -U <user> -P <password> -C \
  -Q "SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, IS_NULLABLE
      FROM INFORMATION_SCHEMA.COLUMNS
      WHERE TABLE_NAME = 'YourTableName'
      ORDER BY ORDINAL_POSITION" \
  -W -s "," -h -1

# Get primary key
sqlcmd -S <server> -d <database> -U <user> -P <password> -C \
  -Q "SELECT COLUMN_NAME
      FROM INFORMATION_SCHEMA.KEY_COLUMN_USAGE
      WHERE TABLE_NAME = 'YourTableName' AND CONSTRAINT_NAME LIKE 'PK%'" \
  -W -h -1

# Get foreign keys
sqlcmd -S <server> -d <database> -U <user> -P <password> -C \
  -Q "SELECT
        fk.name AS FK_Name,
        OBJECT_NAME(fk.parent_object_id) AS Table_Name,
        COL_NAME(fc.parent_object_id, fc.parent_column_id) AS Column_Name,
        OBJECT_NAME(fk.referenced_object_id) AS Referenced_Table,
        COL_NAME(fc.referenced_object_id, fc.referenced_column_id) AS Referenced_Column
      FROM sys.foreign_keys fk
      INNER JOIN sys.foreign_key_columns fc ON fk.object_id = fc.constraint_object_id
      WHERE OBJECT_NAME(fk.parent_object_id) = 'YourTableName'" \
  -W -h -1
```

**Important flags**:
- `-C` : Trust server certificate (equivalent to `TrustServerCertificate=True`)
- `-W` : Remove trailing spaces
- `-h -1` : No column headers (useful for parsing)

### Creating New Features

Use the interactive script generator:

```bash
npm run new-feature
```

This wizard prompts for:
1. **Feature name** (PascalCase: Products, Orders, Customers)
2. **Auth type** (public, protected, admin-only)
3. **Transaction mode** (creates the Service layer or not; it does **not** open a transaction)

Generated files must be manually registered in `MyPlugin.cs`:

```csharp
// In ConfigureServices()
services.AddScoped<MyFeatureRepository>();
services.AddScoped<MyFeatureService>();  // Only if using transactions

// In ConfigureEndpoints()
MyFeatureEndpoints.Map(endpoints);
```

### Packaging for Deployment

```bash
# Create deployment ZIP with plugin metadata
npm run package
# Output: dist/myplugin.1.0.0.zip
```

The ZIP structure includes:
- `plugin.json` (metadata at root)
- `MyPlugin.dll` (compiled plugin)
- Dependencies (if any)
- `migrations/` directory (SQL scripts from `database/`, if `migrations.enabled` is true)

Upload via Backend Host Admin UI or API.

## Key Constraints and Patterns

### Critical: plugin.json vs plugin.json.example

**IMPORTANT**: The CI/CD pipeline uses `plugin.json.example` as the base for the deployment ZIP (to avoid including credentials). When modifying `plugin.json` (adding settings, changing version, etc.), you **MUST also update `plugin.json.example`** to match.

**Files to keep in sync:**
- `plugin.json` - Local development (may contain real values)
- `plugin.json.example` - Template for CI/CD (empty/default values only)

**What happens if you forget:**
- Pipeline builds with outdated `plugin.json.example`
- New settings won't appear in Backend Host admin panel
- Plugin may fail to load or use wrong defaults

### Must Follow
- **All database operations** use SafeQueryBuilder - never raw SQL strings
- **Feature registration** in `MyPlugin.cs` is manual - script doesn't auto-register
- **Connection strings** are injected via `IConfiguration.GetConnectionString("Default")`
- **Endpoint routes** are auto-prefixed with `/api/plugins/{name}/` on the host (no version: the host serves the active one); the DevHost uses `/api/` only
- **Service layer** is needed for business logic and for operations with more than one write

### Naming Conventions
- **Features**: PascalCase folder names (Products, AuditLogs)
- **Endpoints**: Lowercase with hyphens (`products`, `audit-logs`)
- **Database tables**: Prefix with `{PREFIX}_` (e.g., `MP_` for MyPlugin → `MP_Products`)
- **DTOs**: Suffix with Request/Response (CreateProductRequest, ProductResponse)

### Testing Strategy
- Unit tests in `tests/MyPlugin.Tests/` using xUnit
- Focus on business logic validation (request validation, edge cases)
- No integration tests in template (DevHost used for manual endpoint testing)
- Test naming: `MethodName_Scenario_ExpectedResult` pattern

### Database Patterns
- **Primary keys**: Always `{EntityName}Id` (ProductId, ItemId)
- **Timestamps**: `CreatedAt` (required), `UpdatedAt` (optional), `DeletedAt` (soft delete)
- **Audit fields**: `CreatedBy`, `UpdatedBy` stored as usernames (from `BizuitUserContext`)
- **Table prefix**: Use a unique prefix for your plugin (e.g., `MP_`, `OC_`, `RB_`)

### Database Migration Conventions

Migration scripts in `database/` are automatically included in the deployment ZIP under `migrations/` and executed by Backend Host when the admin approves them.

**Naming:**
- Forward: `NNN_DescriptiveName.sql` (3-digit prefix, PascalCase)
- Rollback: `NNN_DescriptiveName.rollback.sql` (companion, optional but recommended)
- Example: `004_AddCategoryToProducts.sql` + `004_AddCategoryToProducts.rollback.sql`

**Rules:**
- Scripts MUST be idempotent (`IF NOT EXISTS`, `IF COL_LENGTH() IS NULL`)
- Use `GO` as batch separator (required for CREATE VIEW/TRIGGER)
- Max 1 MB per script, 5 MB total
- UTF-8 encoding
- NEVER modify an already-applied migration (hash conflict) - create a new numbered script

**Prohibited SQL (blocks upload):**
`xp_cmdshell`, `sp_OA*`, `OPENROWSET`, `OPENQUERY`, `OPENDATASOURCE`, `BULK INSERT`,
`CREATE/DROP/ALTER DATABASE`, `USE [`, `sp_configure`, `RECONFIGURE`,
`CREATE/ALTER ASSEMBLY`, `DBCC`, `SHUTDOWN`, `BACKUP/RESTORE`, `CREATE/ALTER LOGIN`

**Warnings (advisory, doesn't block):**
`DROP TABLE/INDEX/PROCEDURE/VIEW`, `TRUNCATE TABLE`,
`DELETE FROM` without `WHERE`, `UPDATE` without `WHERE`, `EXEC(`/`sp_executesql`

**Enable migrations in `plugin.json`:**
```json
{
  "migrations": {
    "enabled": true
  }
}
```

## Common Tasks

### Add a new authenticated endpoint
1. Create feature with `npm run new-feature` (select "protected")
2. Register repository + service in `MyPlugin.cs → ConfigureServices()`
3. Add endpoint mapping in `MyPlugin.cs → ConfigureEndpoints()`
4. Use `BizuitUserContext` parameter in endpoint handler
5. Add `.RequireAuthorization()` or `.RequireAuthorization("role")`

### Add a search/filter endpoint
1. Add method to repository using `Query()` builder
2. Chain `.WhereEquals()`, `.WhereLike()`, `.WhereGreaterThan()` as needed
3. Return via `ExecuteAsync(query)`
4. Add query parameters to endpoint handler signature
5. Wire through service layer if using transactions

### Add a no-transaction endpoint
1. Create feature with `npm run new-feature` (select "no transaction")
2. Call repository directly from endpoint (no service layer)
3. Add `.NoTransaction()` to endpoint registration
4. Use for logging, high-frequency writes, or fire-and-forget operations

### Debug in production
- Each plugin has Swagger UI at: `https://host/api/plugins/{name}/swagger`
- Check Backend Host logs for plugin load errors
- Verify connection string is configured in Admin Panel
- Ensure database tables exist before activating plugin

## Configuration System

Plugins receive configuration from Backend Host admin panel:

```csharp
public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
{
    // Connection string (configured per plugin in admin)
    var connString = configuration.GetConnectionString("Default");

    // Custom key-value settings
    var apiKey = configuration["MyApiKey"];
    var maxItems = configuration.GetValue<int>("MaxItemsPerPage", 100);
}
```

Configuration is injected at plugin load time and stored per-plugin instance.

### ⚠️ CRITICAL: IConfiguration is NOT available via DI in Backend Host

**The Backend Host does NOT register `IConfiguration` in the DI container.** If you create a service that depends on `IConfiguration`, it will fail at runtime:

```
System.InvalidOperationException: Unable to resolve service for type
'Microsoft.Extensions.Configuration.IConfiguration' while attempting to activate 'MyService'.
```

**❌ DON'T do this** - will fail in Backend Host:
```csharp
// This class depends on IConfiguration via constructor injection
public class MyService
{
    public MyService(IConfiguration configuration) // ❌ Will fail!
    {
        _connectionString = configuration.GetConnectionString("Default");
    }
}

// In ConfigureServices:
services.AddSingleton<MyService>();  // ❌ DI can't resolve IConfiguration
```

**✅ DO this instead** - use factory delegate:
```csharp
// Same class, same constructor
public class MyService
{
    public MyService(IConfiguration configuration)
    {
        _connectionString = configuration.GetConnectionString("Default");
    }
}

// In ConfigureServices - use factory to pass configuration directly:
services.AddSingleton<MyService>(sp =>
{
    return new MyService(configuration);  // ✅ Pass configuration from ConfigureServices scope
});
```

**Why this works**: The `configuration` parameter is available in the `ConfigureServices` method scope. By using a factory delegate, you pass it directly instead of relying on DI resolution.

## Solution Structure

The `.sln` includes three projects:
- **MyPlugin** (`src/MyPlugin/`) - Main plugin DLL
- **MyPlugin.Tests** (`tests/MyPlugin.Tests/`) - xUnit test project
- **DevHost** (`src/DevHost/`) - Local development server (not deployed)

Build outputs go to standard `bin/` and `obj/` directories. Only `MyPlugin.dll` and its dependencies are packaged for deployment.

## Creating a New Plugin from This Template

1. **Copy the entire folder** to your new location
2. **Rename throughout**:
   - Folder: `bizuit-custom-plugin-sample` → `your-plugin-name`
   - Solution: `MyPlugin.sln` → `YourPlugin.sln`
   - Projects: `MyPlugin.csproj` → `YourPlugin.csproj`
   - Namespaces: `MyPlugin` → `YourPlugin`
   - Class: `MyPluginPlugin` → `YourPluginPlugin`
3. **Update plugin.json**:
   - `name`: Your plugin identifier
   - `displayName`: Human-readable name
   - `version`: Start with `1.0.0`
4. **Choose a table prefix**: Use 2-3 letters (e.g., `YP_` for YourPlugin)
5. **Update CLAUDE.md**: Replace generic references with your plugin specifics
6. **Create plugin.json.example**: Copy plugin.json, clear sensitive values
