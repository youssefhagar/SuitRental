# إدارة محل البدل — Suit Rental & Retail Manager

Arabic, right-to-left Windows desktop application for a men's suit rental and retail shop.

> **Build status of this delivery.** The code was written on Linux without access to NuGet.
> The business layer was compiled and its tests pass. The view models were type-checked against
> stand-ins for CommunityToolkit.Mvvm, and XAML bindings and resource names were checked by script.
> **The WPF project and the Entity Framework layer have never been compiled or run, and the
> installer has not been generated.** Expect to fix some build or layout problems on first build.

## Run it (Windows 10/11, x64)

1. Install the SDK: `winget install Microsoft.DotNet.SDK.10`
2. In this folder: `powershell -ExecutionPolicy Bypass -File .\run.ps1`
   (or open `SuitRental.slnx` in a current Visual Studio and start `SuitRental.Desktop`).

The first run needs internet access to download the NuGet packages.

## Build the installer

1. `winget install JRSoftware.InnoSetup`
2. `powershell -ExecutionPolicy Bypass -File .\build.ps1`

This runs both test programs, publishes a self-contained build to `artifacts\publish`
(the shop PC needs no .NET install) and creates `artifacts\installer\SuitRental-Setup-1.0.0.exe`.
The installer is not code-signed, so Windows SmartScreen will warn on first launch.

Alternative: push the folder to GitHub; `.github/workflows/build.yml` does the same on a
Windows runner and attaches the installer to the run.

## Where the data is

| What | Location |
|---|---|
| Database | `%LOCALAPPDATA%\SuitRental\suitrental.db` |
| Product images | `%LOCALAPPDATA%\SuitRental\Images` |
| Daily database copies (last 14) | `%LOCALAPPDATA%\SuitRental\Backups` |
| Error logs | `%LOCALAPPDATA%\SuitRental\Logs` |

Updating or uninstalling the program leaves this folder untouched. Data is per Windows user.
To back up: close the program and copy the whole folder. To restore a daily copy: close the
program, rename `suitrental.db`, and copy the chosen file in under that name.
For trials, set the `SUITRENTAL_DATA` environment variable to use a different folder.

## Features

- **الرئيسية** — today's hand-overs and returns, late bookings, next 7 days, a "suit rail" showing every piece by status, balances owed, recent activity, quick actions.
- **الحجوزات** — several suits per booking, live availability check, overlap prevention with a configurable cleaning buffer, prices, discount, extra charges, deposit, payments, refunds, cancellation with reason.
- **العملاء والمقاسات** — profile, measurement history, rentals, purchases, balances.
- **المخزون** — rental pieces and retail stock, image upload/replace/remove, search and filters (including "available between two dates"), table and picture views, archive.
- **تجهيز وتسليم البدل** — board from reserved to returned, plus the cleaning / maintenance / alteration queue.
- **المبيعات** — counter sales that update stock, with void.
- **التقارير** — bookings, revenue and collection, most and least rented, customers, inventory. Excel export; print or save as PDF via "Microsoft Print to PDF".
- **تحليلات المحل** — collection over time, current suit status, most rented suits, and booked value by suit category.
- **الإعدادات** — shop details, cleaning buffer, sounds on/off and volume, data folder, removable demo data.

Shortcuts: `Ctrl+N` new booking, `F5` refresh.

## How the rules work

- A booking blocks its suits from pickup through return **plus the buffer days** (default 1).
- A suit not returned on time stays blocked and shows as متأخرة. "Late" is worked out from the dates, never stored.
- Stages: محجوزة ← تحت التجهيز ← جاهزة للاستلام ← تم التسليم ← تم الاسترجاع. After return each suit goes to cleaning unless you choose otherwise.
- On the rail and in inventory, a reservation shows a suit as محجوزة from 2 days before pickup.
- Booked value, deposit, money collected and remaining balance are kept separate. Cancelled bookings owe nothing; money kept after cancellation stays in the cash figures.
- Each physical rental suit is its own record with its own code. Retail goods are tracked by quantity.

## Project layout

```
src/SuitRental.Domain          entities and money rules
src/SuitRental.Application     availability, booking lifecycle, finance, reports, Excel writer, sounds
src/SuitRental.Infrastructure  EF Core + SQLite, image files, database start-up
src/SuitRental.Desktop         WPF views, view models, theme
tests/                         business rule tests; SQLite round-trip tests
installer/                     Inno Setup script
```

Stack: C#, .NET 10, WPF/XAML, MVVM with CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting and
DependencyInjection, Entity Framework Core, SQLite, Lucide icons (ISC), Cairo font (OFL).

## Limitations

- One computer, one user at a time; no logins, network sharing or cloud sync.
- Sales are paid in full; there are no instalment sales or partial product returns (void the invoice).
- A payment cannot be edited or deleted; record a refund to correct it.
- No barcode scanning, receipt printing or SMS/WhatsApp reminders.
- No backup/restore button (manual copy, see above).
- PDF comes from the Windows print dialog. Dialog boxes of Windows itself follow the Windows language.
- The database is created with `EnsureCreated` and a version number. There are no EF migrations yet: before changing any table in a future version, add an upgrade step in `DatabaseInitializer`.
- Each operation loads the tables it needs into memory. This suits a single shop; very large histories (tens of thousands of bookings) would need paged queries.

## دليل سريع

1. من «الإعدادات» اكتب اسم المحل. (يمكنك تجربة البيانات التجريبية ثم حذفها.)
2. من «المخزون» أضف كل بدلة بكودها ومقاسها وسعرها وصورتها.
3. اضغط «حجز جديد»: اختر العميل (أو أضفه بمقاساته)، حدد التواريخ، أضف البدل، سجّل العربون.
4. تابع التجهيز والتسليم والاسترجاع من «تجهيز وتسليم البدل» أو من الرئيسية.
5. بعد الغسيل اضغط «أصبحت جاهزة».
