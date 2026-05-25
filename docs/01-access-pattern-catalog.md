# AdventureWorks to DynamoDB – Access Pattern Catalog

**Project Goal**: Modernize AdventureWorks OLTP + DW from .NET + SQL Server to .NET + DynamoDB (single-table design) with a realistic analytics story.

**Methodology**: Following *The DynamoDB Book* by Alex DeBrie (especially Chapters 7–8 and the Strategies chapters).

**Key Principle**: Define **all access patterns first**, before designing any DynamoDB table structure.

---

## Sources Used

1. **Stored Procedures** in `sql/adventure-works/oltp-install-script/instawdb.sql`
2. **Views** (these often represent common reporting and application queries)
3. **Inferred patterns** — realistic access patterns used by .NET applications against AdventureWorks (based on common Microsoft samples, tutorials, and typical line-of-business usage).

> Note: This version of AdventureWorks only ships with 9 stored procedures. The views and inferred patterns are therefore critical.

---

## 1. Sales Domain (Highest Priority)

This domain typically drives the majority of access patterns in a typical company using AdventureWorks. It is the best candidate to model first for demonstrating single-table design value.

### 1.1 Detailed Sales Access Patterns

This table expands the Sales patterns with significantly more detail to support accurate DynamoDB modeling (based on *The DynamoDB Book* methodology).

| ID | Access Pattern | Description | Primary Entities | Access Criteria | Data Shape Requirements | Sort / Pagination | Type | Frequency & Importance | DynamoDB Challenges |
|----|----------------|-------------|------------------|-------------------|--------------------------|-------------------|------|------------------------|---------------------|
| **S1** | Get full Sales Order details | Retrieve a complete order including header, all line items, product info, and customer summary | `SalesOrderHeader`, `SalesOrderDetail`, `Product`, `Customer`, `Person` | `SalesOrderID` (exact) | Header + 1–N line items with Product Name, UnitPrice, Qty, LineTotal. Often needs Customer name + territory | By `SalesOrderDetailID` (natural order) | Read | Very High – Order details screen, packing slips, customer service | Fetching 1 header + variable number of detail items in one request (item collection) |
| **S2** | Get order history for a Customer | List recent or all orders for a specific customer with summary totals | `SalesOrderHeader`, `Customer`, `Person` (optional) | `CustomerID`, optional date range, Status | OrderID, OrderDate, Status, TotalDue, SalesPerson name | `OrderDate` DESC, pagination | Read | Very High – Customer portal, account history, sales rep view | One-to-many relationship (Customer → Orders). Time-based queries. |
| **S3** | Sales performance by SalesPerson + Fiscal Year | Pivoted yearly sales totals per salesperson (management report) | `SalesPerson`, `SalesOrderHeader`, `Person`, `SalesTerritory` | Fiscal Year(s), optional `TerritoryID` | SalesPerson name, Territory, YTD/Year totals | Usually by Territory or SalesYTD | Read | High – Executive dashboards, compensation | Aggregation + pivoting. Analytics-style access pattern on transactional data. |
| **S4** | SalesPerson performance dashboard | Current period performance for a specific salesperson | `SalesPerson`, `SalesOrderHeader`, `SalesTerritory` | `SalesPersonID` (BusinessEntityID), date range | Quota, YTD, Bonus, Commission, recent order count + value | Recent orders first | Read | High – Sales rep self-service + manager view | Mix of current aggregates + recent activity |
| **S5** | Orders by Sales Territory | List or aggregate orders within a territory for a time period | `SalesOrderHeader`, `SalesTerritory`, `SalesPerson` | `TerritoryID`, date range, optional Status | Order count, total revenue, top salespeople in territory | Date or revenue | Read | High – Regional management reporting | Territory + time-based range queries |
| **S6** | Advanced order search / filter | Filter and search orders across multiple dimensions | `SalesOrderHeader`, `Customer`, `SalesPerson`, `SalesTerritory` | Multiple: Date range, Status, TotalDue range, SalesPersonID, TerritoryID, OnlineOrderFlag | Summary list (not full details) | Flexible (OrderDate, TotalDue, Status) + pagination | Read | High – Internal tools, customer service search | Highly variable query patterns – difficult with single table |
| **S7** | Rich Customer 360 view | Get customer profile + recent orders + store info (if B2B) | `Customer`, `Person` or `Store`, `Address`, `SalesOrderHeader` | `CustomerID` | Customer/Store name, primary address, 5–10 most recent orders with totals | Recent orders first | Read | High – Sales + support workflows | Multiple entity types + one-to-many in one request |
| **S8** | Place new Sales Order | Create SalesOrderHeader + multiple SalesOrderDetail rows atomically | `SalesOrderHeader` + N × `SalesOrderDetail` | N/A (write) | Full header + line items. Must validate inventory, pricing, customer credit | N/A | Write (transactional) | Very High – Core business transaction | Multi-item write. Potential conditional checks (inventory). |
| **S9** | Update order status / fulfillment | Update shipping status, ship date, tracking on an order | `SalesOrderHeader` (sometimes Detail) | `SalesOrderID` | Status, ShipDate, CarrierTrackingNumber (on details) | N/A | Write | High – Order management workflows | Partial updates, possible updates to many detail rows |
| **S10** | Top selling products in period | Find best-selling products by quantity or revenue in a time window | `SalesOrderDetail`, `Product`, `SalesOrderHeader` | Date range, optional Category/Subcategory | ProductID, Name, Total Qty, Total Revenue | By revenue or quantity DESC, Top N | Read | Medium-High – Merchandising & planning | Aggregation + ranking across many items |
| **S11** | Recent orders for a SalesPerson | Quick list of orders taken by a rep in the last X days | `SalesOrderHeader`, `Customer` | `SalesPersonID`, date range | OrderID, Date, Customer name, TotalDue, Status | `OrderDate` DESC | Read | High – Daily sales rep workflow | Time-based range on partition key |

### 1.2 Additional Sales-Related Patterns (Lower Frequency but Important)

| ID | Access Pattern | Description | Key Criteria | Type | Notes |
|----|----------------|-------------|--------------|------|-------|
| S12 | Get order by `SalesOrderNumber` (human-readable) | Lookup using the generated `SO#####` number | `SalesOrderNumber` | Read | Convenience access pattern |
| S13 | Orders containing a specific Product | Find all orders that included a particular product | `ProductID` + date range | Read | Useful for product issues/recalls |
| S14 | Sales by reason (promotion analysis) | Aggregate orders by `SalesReason` | `SalesReasonID`, date range | Read | Uses `SalesOrderHeaderSalesReason` junction |
| S15 | Credit card / payment related queries | Orders paid with specific credit card | `CreditCardID` | Read | Compliance / fraud related (lower volume) |

### 1.3 Key Characteristics of the Sales Domain

- **Strong one-to-many relationships**: Customer → Orders, Order → Order Lines
- **Time-based access** is extremely common (date ranges)
- **Multiple access angles**: By Customer, By SalesPerson, By Territory, By Product, By Status
- **Mix of transactional and analytical** access within the same data
- **Denormalization opportunities** are high (e.g., storing Customer name + Territory on the Order item)

---

## 2. Human Resources / Employee Domain

This domain contains some of the **highest-value explicit stored procedures** in the current AdventureWorks dataset — particularly the recursive hierarchy procedures. These are excellent for demonstrating advanced DynamoDB modeling techniques.

### 2.1 Detailed Employee / HR Access Patterns

| ID | Access Pattern | Description | Primary Entities | Access Criteria | Data Shape Requirements | Sort / Pagination | Type | Frequency & Importance | DynamoDB Challenges |
|----|----------------|-------------|------------------|-------------------|--------------------------|-------------------|------|------------------------|---------------------|
| **H1** | Get management chain upward (org hierarchy up) | Show the full reporting line from an employee up to the CEO / top of the tree | `Employee`, `Person` | `BusinessEntityID` (the employee) | Employee + all managers up the chain, including OrgNode path, JobTitle, RecursionLevel | By RecursionLevel (or OrgNode) | Read | High – Org chart viewers, approval workflows, "My Managers" view | Classic recursive hierarchy. One of the best patterns to showcase DynamoDB hierarchy strategies. |
| **H2** | Get all direct + indirect reports (org hierarchy down) | Explode the full subtree of employees reporting to a manager | `Employee`, `Person` | `BusinessEntityID` (the manager) | All descendants + their level in the tree, manager name at each level | By RecursionLevel, then OrgNode | Read | High – Team views, headcount reporting, manager dashboards | Downward tree traversal. Needs efficient way to query all descendants. |
| **H3** | Get rich employee profile | Employee core data + current department + current manager + contact info | `Employee`, `Person`, `Department`, `EmployeeDepartmentHistory`, `EmailAddress`, `PersonPhone` | `BusinessEntityID` | Employee details, JobTitle, HireDate, Department, Current Manager, multiple contact methods | N/A (single entity + small collections) | Read | Very High – Employee directory, HR self-service, "About this person" | Multiple related entities (Person is central). Contact info is multi-valued. |
| **H4** | Full-text search job candidate resumes | Search resumes using SQL Server full-text capabilities | `JobCandidate` | Free-text search string, optional thesaurus/inflectional flags | JobCandidateID + Rank (from full-text engine) | By Rank DESC | Read | Medium – Recruiting / HR search | Full-text search is not native in DynamoDB. Requires external search (OpenSearch, etc.) or attribute-based search. |
| **H5** | Update employee personal / hire / login info | Targeted updates to employee records (personal info, hire date, login) | `Employee`, `Person` | `BusinessEntityID` | Specific attributes being updated | N/A | Write | Medium-High – HR maintenance workflows | Straightforward item update, but may touch multiple tables in SQL (Person + Employee). |
| **H6** | List employees in a department (current assignments) | Show everyone currently in a specific department | `Employee`, `Person`, `Department`, `EmployeeDepartmentHistory` | `DepartmentID`, current date (for history) | Employee name, JobTitle, HireDate, Manager | Usually by last name or job title | Read | High – Department directories, org planning | Point-in-time "current" view requires filtering history tables. |
| **H7** | Employee contact information lookup | Retrieve all ways to contact an employee | `Person`, `EmailAddress`, `PersonPhone`, `Address`, `BusinessEntityAddress` | `BusinessEntityID` | Multiple emails, phones, and addresses (with address type) | N/A | Read | High – Internal directory, emergency contact, collaboration tools | Multi-valued attributes and relationships on the core Person entity. |
| **H8** | Find employees by attributes | Search/filter employees by job title, hire date range, manager, etc. | `Employee`, `Person` | JobTitle (partial), HireDate range, `ManagerID`, Department | Summary employee list | Flexible (name, hire date, title) + pagination | Read | Medium-High – HR reporting and search | Highly variable filtering — similar challenge to Sales order search. |
| **H9** | View employee + full reporting structure context | For a given employee, show their manager + their own direct reports | `Employee`, `Person` | `BusinessEntityID` | The employee, their direct manager, and their direct reports | N/A | Read | Medium – Team pages, "My Team + My Manager" views | Requires combining upward and downward traversal in one view. |

### 2.2 Additional HR-Related Patterns

| ID | Access Pattern | Description | Key Criteria | Type | Notes |
|----|----------------|-------------|--------------|------|-------|
| H10 | Job candidate full profile | Get complete candidate record including resume XML + employment/education history | `JobCandidate` + related views | Read | Recruiting workflow |
| H11 | Employee department history | See all departments an employee has been in over time | `EmployeeDepartmentHistory` | Read | Audit / career path view |
| H12 | SalesPerson performance linked to Employee | Combine Employee data with SalesPerson quotas and YTD | `Employee`, `SalesPerson`, `SalesPersonQuotaHistory` | Read | Sales management views |

### 2.3 Key Characteristics & Modeling Challenges – Employee Domain

- **Recursive hierarchy** (H1 & H2) is the standout pattern. This is one of the classic hard problems in DynamoDB and maps extremely well to the strategies in *The DynamoDB Book* (Chapters 11–12 on one-to-many and hierarchical data).
- The `OrganizationNode` (hierarchyid in SQL) is a major modeling consideration — we will need to decide how to represent tree structures in DynamoDB.
- `Person` is a central party entity shared with Sales, Purchasing, etc. (strong cross-domain pattern).
- Mix of structured data + semi-structured (resume XML in JobCandidate).
- Point-in-time queries against history tables (EmployeeDepartmentHistory) are common.

**This domain is an excellent candidate for early modeling** after Sales, because the recursive patterns force us to make concrete decisions about hierarchy representation in DynamoDB.

---

## 3. Production Domain

The Production domain contains strong recursive patterns (especially Bill of Materials) that complement the Employee hierarchy patterns. It also has heavy temporal and inventory-related access patterns, which are common in manufacturing and supply chain systems.

### 3.1 Detailed Production Access Patterns

| ID | Access Pattern | Description | Primary Entities | Access Criteria | Data Shape Requirements | Sort / Pagination | Type | Frequency & Importance | DynamoDB Challenges |
|----|----------------|-------------|------------------|-------------------|--------------------------|-------------------|------|------------------------|---------------------|
| **P1** | Explode Bill of Materials (multi-level) | Get all components (recursively) required to build a product as of a specific date, including quantities and costs | `BillOfMaterials`, `Product` | `ProductAssemblyID` (starting product), `CheckDate` | ComponentID, Name, PerAssemblyQty, BOMLevel, StandardCost, ListPrice, RecursionLevel | By BOMLevel, then ComponentID | Read | Very High – Manufacturing planning, costing, MRP systems | Recursive hierarchy with effective dating (StartDate / EndDate). One of the best patterns alongside Employee hierarchy. |
| **P2** | Where-used / component usage analysis | Find all products that use a specific component (reverse BOM explosion) | `BillOfMaterials`, `Product` | `ComponentID`, optional date | All parent assemblies that use this component, with quantities | By assembly level or product name | Read | High – Engineering change impact analysis, recalls | Reverse tree traversal (find all parents of a node). |
| **P3** | Product catalog browsing + filtering | Browse and search the product catalog with category, attributes, and descriptions | `Product`, `ProductSubcategory`, `ProductCategory`, `ProductModel`, `ProductDescription` | Category, Subcategory, Color, Size, Model, search text, price range | Product details + category path + description (multi-language via culture) | Name, ListPrice, or relevance | Read | Very High – E-commerce style product browsing | Multi-dimensional filtering + denormalized category + description data. |
| **P4** | Current inventory by product and location | Get real-time or near-real-time stock levels | `ProductInventory`, `Product`, `Location` | `ProductID` and/or `LocationID` | Quantity, Bin, Shelf, ModifiedDate | By location or quantity | Read | High – Warehouse operations, availability checks | Point-in-time inventory with location dimension. |
| **P5** | Product cost and price history | View historical cost and list price changes for a product over time | `Product`, `ProductCostHistory`, `ProductListPriceHistory` | `ProductID`, date range | Cost or price + StartDate / EndDate for each historical record | By date DESC | Read | Medium-High – Costing, pricing analysis, compliance | Temporal / slowly-changing dimension patterns. |
| **P6** | Work orders for a product | List manufacturing work orders for a specific product | `WorkOrder`, `Product`, `WorkOrderRouting` (optional) | `ProductID`, date range, status | OrderQty, StockedQty, ScrappedQty, Start/End/Due dates, scrap reason | By DueDate or StartDate | Read | High – Production scheduling and tracking | Time-based + status filtering on manufacturing orders. |
| **P7** | Product + full specifications | Get a product with model, category, description, and photo references | `Product`, `ProductModel`, `ProductSubcategory`, `ProductDescription`, `ProductPhoto` | `ProductID` | Rich product object including specs, descriptions, images | N/A | Read | High – Product detail pages | Heavy denormalization opportunity (embed specs and descriptions). |
| **P8** | Low stock / reorder point alerts | Find products below safety stock or reorder point | `Product`, `ProductInventory` | Current quantity vs SafetyStockLevel / ReorderPoint | Product + current inventory levels | By quantity ascending | Read | Medium – Inventory management | Aggregation / filtering across inventory items. |

### 3.2 Additional Production Patterns

| ID | Access Pattern | Description | Key Criteria | Type | Notes |
|----|----------------|-------------|--------------|------|-------|
| P9 | Bill of Materials as of effective date with full costing | Same as P1 but also roll up total cost | `BillOfMaterials`, `Product` | Read | Used for product costing |
| P10 | Routing / manufacturing steps for a work order | Get detailed steps and locations for a work order | `WorkOrder`, `WorkOrderRouting`, `Location` | Read | Production execution |
| P11 | Product reviews and ratings | Customer reviews for a product | `ProductReview` | Read | E-commerce / quality feedback |

### 3.3 Key Characteristics & Modeling Challenges – Production Domain

- **Recursive hierarchical data** (P1 & P2) — very similar challenge to the Employee org chart. Effective dating (`StartDate`/`EndDate`) adds significant complexity.
- **Heavy temporal patterns**: Cost/price history, BOM effective dates, work order scheduling.
- **Inventory** is a classic many-to-one (Product → multiple Locations) with quantity tracking.
- **Product** is a rich entity with many attributes that are frequently queried together (good candidate for denormalization).
- Strong relationships to Sales (via `SpecialOfferProduct`, `ProductVendor`, etc.).

This domain pairs extremely well with both Sales and the Employee hierarchy for demonstrating advanced single-table strategies (hierarchies + temporal data).

---

## 4. Cross-Cutting / Person Domain (Foundational)

The `Person` entity (and its related BusinessEntity relationships) is one of the most important cross-cutting concerns in AdventureWorks. It serves as the central "Party" concept that connects Customers, Employees, Vendors, Store contacts, and Sales People. Getting Person modeling right is critical for a clean single-table design.

### 4.1 Detailed Cross-Cutting / Person Access Patterns

| ID | Access Pattern | Description | Primary Entities | Access Criteria | Data Shape Requirements | Sort / Pagination | Type | Frequency & Importance | DynamoDB Challenges |
|----|----------------|-------------|------------------|-------------------|--------------------------|-------------------|------|------------------------|---------------------|
| **X1** | Get full contact profile for a Person | Retrieve a person with all addresses, phones, emails, and contact types | `Person`, `BusinessEntity`, `Address`, `PersonPhone`, `EmailAddress`, `BusinessEntityAddress`, `AddressType`, `PhoneNumberType` | `BusinessEntityID` | Name, PersonType, multiple addresses (with type), multiple phones, multiple emails | N/A (profile view) | Read | Very High – Almost every domain needs this | Multi-valued relationships (1 Person → many Addresses/Phones/Emails). Central to almost all item collections. |
| **X2** | Resolve Person to all related roles/entities | Given a Person, find all the roles they play (Customer, Employee, Vendor contact, Store contact, Sales Person) | `Person`, `Customer`, `Employee`, `Vendor`, `Store`, `BusinessEntityContact` | `BusinessEntityID` | All linked entities + their types | N/A | Read | High – "Who is this person in our system?" views | Person as a hub entity. Requires good indexing/GSI strategy to query from Person outward. |
| **X3** | Get all contacts for a Store or Vendor | List people associated with a business entity (Store or Vendor) | `Store` / `Vendor`, `BusinessEntityContact`, `Person`, `ContactType` | `StoreID` or `BusinessEntityID` (Vendor) | Person name, ContactType (e.g. Purchasing Manager), phone/email | By contact type or name | Read | High – B2B account management | Junction table pattern between BusinessEntity and Person. |
| **X4** | Customer 360 via Person (Individual customers) | For individual customers, get full demographics + contact info + recent activity | `Person`, `Customer`, `Address`, `EmailAddress`, `PersonPhone`, `SalesOrderHeader` (recent) | `BusinessEntityID` or `CustomerID` | Demographics (XML), contact details, recent orders | Recent activity first | Read | High – Consumer-facing customer profiles | Combines structured Person data + XML Demographics + one-to-many orders. |
| **X5** | Address lookup / validation with geographic hierarchy | Find or validate addresses using state/province and country | `Address`, `StateProvince`, `CountryRegion` | Address fields or StateProvinceID + CountryRegionCode | Full address + normalized state/country names | N/A | Read | Medium-High – Checkout, data entry, reporting | Geographic hierarchy denormalization decision. |
| **X6** | Search people by name or contact info | Find people across the system by name, email, or phone | `Person`, `EmailAddress`, `PersonPhone` | Name (partial), Email, PhoneNumber | Basic person info + matched contact method | By relevance or name | Read | High – Internal search, customer service | Cross-table search in SQL → will require GSI or external search service in DynamoDB. |
| **X7** | Get Person + credit cards on file | Retrieve payment methods associated with a person | `Person`, `PersonCreditCard`, `CreditCard` | `BusinessEntityID` | Card type, last 4 digits, expiration (masked) | N/A | Read | Medium – Account / payment views | Sensitive data handling + relationship to Person. |
| **X8** | Get Person demographics (for Individuals) | Access the XML demographics survey data stored on Person | `Person` (Demographics column) | `BusinessEntityID` | XML content (marital status, education, home ownership, etc.) | N/A | Read | Medium – Marketing segmentation, analytics | XML data in relational DB → will likely become Map or flattened attributes in DynamoDB. |

### 4.2 Additional Cross-Cutting Patterns

| ID | Access Pattern | Description | Key Criteria | Type | Notes |
|----|----------------|-------------|--------------|------|-------|
| X9 | Additional contact info (XML) | Retrieve the flexible AdditionalContactInfo XML on a Person | `Person.AdditionalContactInfo` | Read | Semi-structured contact data |
| X10 | Change Person name or contact info | Update core name or primary contact details | `Person`, contact tables | Write | Common maintenance operation |
| X11 | Link a new contact method to a Person | Add a new phone, email, or address | Related contact tables | Write | Often part of customer/employee onboarding |

### 4.3 Key Characteristics & Modeling Challenges – Person Domain

- **Person as the central "Party" hub**: One of the strongest arguments for single-table design. Many different entity types (Customer, Employee, Vendor, Store) ultimately relate back to a Person.
- **Multi-valued contact information**: Addresses, phones, and emails with types are classic "one-to-many" that benefit heavily from item collections or nested Maps/Lists.
- **PersonType** is extremely important (`EM`, `IN`, `SP`, `SC`, `VC`, `GC`). This will heavily influence PK/SK design and GSI strategies.
- **XML columns** (`Demographics` and `AdditionalContactInfo`) represent semi-structured data that will need careful mapping to DynamoDB attribute types.
- **High reuse across domains**: Decisions made here will impact Sales, HR, Purchasing, and Production modeling.
- **Search requirements** (X6) often push teams toward secondary indexes or external search services (OpenSearch, etc.).

This domain is foundational. Getting the Person + Contact patterns right will make the rest of the single-table design significantly cleaner.

---

## 5. High-Priority Patterns – Detailed Field Requirements

To make the catalog even more useful for DynamoDB design, this section provides **specific field-level requirements** for the most critical access patterns. These will directly inform what attributes we need to store (and potentially denormalize) in DynamoDB items.

### 5.1 Sales Domain – Key Patterns

**S1 – Get Full Sales Order Details** (Highest priority transactional read)

**Core Required Fields:**

- **SalesOrderHeader**: SalesOrderID, RevisionNumber, OrderDate, DueDate, ShipDate, Status, OnlineOrderFlag, SalesOrderNumber, PurchaseOrderNumber, AccountNumber, CustomerID, SalesPersonID, TerritoryID, BillToAddressID, ShipToAddressID, ShipMethodID, CreditCardID, SubTotal, TaxAmt, Freight, TotalDue, Comment, ModifiedDate
- **SalesOrderDetail**: SalesOrderDetailID, CarrierTrackingNumber, OrderQty, ProductID, SpecialOfferID, UnitPrice, UnitPriceDiscount, LineTotal
- **Product** (joined): Name, ProductNumber, Color, Size, Weight, ProductSubcategoryID
- **Customer** (summary): CustomerID, AccountNumber, StoreID / PersonID

**Common Denormalization Targets:**
- Customer name (from Person)
- SalesPerson name + Territory name
- Product Name + Category on each line item

**S2 – Get Customer Order History**

**Core Required Fields:**
- **SalesOrderHeader**: SalesOrderID, OrderDate, Status, SubTotal, TaxAmt, Freight, TotalDue, SalesPersonID, TerritoryID
- **Customer**: AccountNumber
- **Person** (if Individual): FirstName, LastName
- **SalesPerson** + **Person**: Sales rep name (frequently displayed)

**Pagination & Sorting:** Typically `OrderDate DESC`, 10–20 records per page.

### 5.2 Human Resources – Key Patterns

**H1 – Get Management Chain Upward (Recursive)**

**Core Required Fields (per level):**
- **Employee**: BusinessEntityID, OrganizationNode, JobTitle, HireDate
- **Person**: FirstName, LastName, Title
- Computed: RecursionLevel, ManagerFirstName, ManagerLastName, OrganizationNode.ToString()

**H2 – Get All Reports Downward (Recursive)**

Same core fields as H1, but starting from manager and traversing children.

**H3 – Rich Employee Profile**

**Core Required Fields:**
- **Employee**: BusinessEntityID, JobTitle, HireDate, SalariedFlag, VacationHours, SickLeaveHours, OrganizationNode
- **Person**: FirstName, MiddleName, LastName, Suffix, Demographics (XML), AdditionalContactInfo (XML)
- **EmployeeDepartmentHistory** (current): DepartmentID, StartDate
- **Department**: Name, GroupName
- Contact info: All rows from EmailAddress, PersonPhone, Address (via BusinessEntityAddress)

### 5.3 Production – Key Patterns

**P1 – Bill of Materials Explosion (Multi-level)**

**Core Required Fields (per component level):**
- **BillOfMaterials**: ProductAssemblyID, ComponentID, StartDate, EndDate, UnitMeasureCode, BOMLevel, PerAssemblyQty
- **Product** (component): Name, ProductNumber, StandardCost, ListPrice, FinishedGoodsFlag
- **Product** (assembly): Name (for context)

**Important Filters:** `@CheckDate >= StartDate AND @CheckDate <= ISNULL(EndDate, @CheckDate)`

**P3 – Product Catalog Search / Browse**

**Core Required Fields:**
- **Product**: ProductID, Name, ProductNumber, Color, Size, Weight, ListPrice, StandardCost, ProductSubcategoryID, ProductModelID, SellStartDate, SellEndDate, DiscontinuedDate
- **ProductSubcategory** + **ProductCategory**: Names for navigation
- **ProductDescription**: Description (filtered by CultureID)

### 5.4 Cross-Cutting – Key Patterns

**X1 – Full Person Contact Profile**

**Core Required Fields:**
- **Person**: BusinessEntityID, PersonType, Title, FirstName, MiddleName, LastName, Suffix, EmailPromotion, Demographics (XML), AdditionalContactInfo (XML)
- **EmailAddress**: EmailAddress (multiple)
- **PersonPhone**: PhoneNumber, PhoneNumberTypeID (multiple)
- **Address** (via BusinessEntityAddress + AddressType): AddressLine1, AddressLine2, City, StateProvinceID, PostalCode, CountryRegionCode, AddressType

---

### 5.5 Additional High-Value Patterns with Field Details

#### Sales Domain

**S6 – Advanced Order Search / Filter** (One of the hardest patterns)

**Core Required Fields (for search results list):**
- **SalesOrderHeader**: SalesOrderID, SalesOrderNumber, OrderDate, Status, TotalDue, SalesPersonID, TerritoryID, CustomerID
- **Customer** + **Person** or **Store**: Account number + name
- **SalesPerson** + **Person**: Sales rep name (for display in results)

**Common Filters Used Together:**
- Date range on OrderDate
- Status (1-8)
- TotalDue range
- SalesPersonID
- TerritoryID
- OnlineOrderFlag

**Pagination:** Almost always required, usually sorted by OrderDate DESC.

**S8 – Create New Sales Order (Write Pattern)**

**Data Written:**
- **SalesOrderHeader**: Most columns listed in S1 (except computed ones like TotalDue and SalesOrderNumber)
- **SalesOrderDetail** (1 to N rows): OrderQty, ProductID, SpecialOfferID, UnitPrice, UnitPriceDiscount
- Often involves reading current pricing, special offers, and inventory before writing

**Key Challenge:** Atomic multi-item write with potential conditional checks.

#### Human Resources Domain

**H6 – List Employees in a Specific Department (Current)**

**Core Required Fields:**
- **EmployeeDepartmentHistory**: BusinessEntityID, DepartmentID, StartDate, EndDate
- **Employee**: BusinessEntityID, JobTitle, OrganizationNode, HireDate
- **Person**: FirstName, LastName
- **Department**: Name, GroupName

**Important Filter:** EndDate IS NULL (for current assignments)

**H7 – Employee Full Contact Information**

**Core Required Fields:**
- **Person** + **Employee** (core profile)
- **EmailAddress** (all rows)
- **PersonPhone** (all rows with type)
- **Address** + **BusinessEntityAddress** + **AddressType** (multiple addresses)

#### Production Domain

**P4 – Current Inventory by Product and/or Location**

**Core Required Fields:**
- **ProductInventory**: ProductID, LocationID, Shelf, Bin, Quantity, ModifiedDate
- **Product**: Name, ProductNumber, SafetyStockLevel, ReorderPoint
- **Location**: Name

**Common Access Angles:**
- All inventory for one Product
- All inventory at one Location
- Products below reorder point (low stock report)

**P5 – Product Cost and Price History**

**Core Required Fields:**
- **ProductCostHistory**: ProductID, StartDate, EndDate, StandardCost, ModifiedDate
- **ProductListPriceHistory**: ProductID, StartDate, EndDate, ListPrice, ModifiedDate
- **Product**: Current Name, StandardCost, ListPrice (for context)

**Sorting:** Almost always by StartDate DESC.

---

### 5.6 More High-Value Patterns with Field Specifications

#### Sales Domain

**S3 – Sales by SalesPerson by Fiscal Year** (Reporting / Analytics style)

**Core Required Fields:**
- **SalesPerson**: BusinessEntityID, TerritoryID, SalesYTD, SalesLastYear, Bonus, CommissionPct
- **SalesOrderHeader**: SalesPersonID, OrderDate, SubTotal
- **Person**: FirstName, LastName (for salesperson name)
- **SalesTerritory**: Name, CountryRegionCode

**Special Characteristics:**
- Heavily pivoted in the original view (`vSalesPersonSalesByFiscalYears`)
- Fiscal year is derived from `YEAR(DATEADD(m, 6, OrderDate))`
- This is a classic example of an OLTP system being used for reporting

**S10 – Top Selling Products in a Period**

**Core Required Fields:**
- **SalesOrderDetail**: ProductID, OrderQty, LineTotal, UnitPrice
- **SalesOrderHeader**: OrderDate, Status
- **Product**: Name, ProductNumber, ProductSubcategoryID
- **ProductSubcategory** + **ProductCategory** (for grouping)

**Common Requirements:**
- Date range filter
- Group by ProductID
- Order by SUM(LineTotal) or SUM(OrderQty) DESC
- Often limited to Top 10 / Top 50

#### Human Resources Domain

**H4 – Full-Text Search on Job Candidate Resumes**

**Core Required Fields:**
- **JobCandidate**: JobCandidateID, BusinessEntityID, Resume (XML column containing the actual resume data)
- Full-text search results typically return: JobCandidateID + RANK

**Special Notes:**
- Uses SQL Server `CONTAINSTABLE` or `FREETEXTTABLE`
- The Resume is stored as XML
- This pattern often requires an external search service (e.g., OpenSearch) in a DynamoDB architecture

#### Production Domain

**P6 – Work Orders for a Product**

**Core Required Fields:**
- **WorkOrder**: WorkOrderID, ProductID, OrderQty, StockedQty, ScrappedQty, StartDate, EndDate, DueDate, ScrapReasonID
- **Product**: Name, ProductNumber
- **WorkOrderRouting** (frequently joined): OperationSequence, LocationID, ScheduledStartDate, ScheduledEndDate, ActualStartDate, ActualEndDate
- **Location**: Name (from routing)

**Common Access Patterns:**
- All work orders for one product
- Work orders by date range + status
- Scrap analysis

#### Cross-Cutting Domain

**X2 – Resolve a Person to All Related Business Roles**

**Core Required Fields:**
- **Person**: BusinessEntityID, PersonType, FirstName, LastName
- **Employee**: BusinessEntityID (if the person is an employee)
- **SalesPerson**: BusinessEntityID (if the person is in sales)
- **Customer**: CustomerID, PersonID, StoreID (if the person is linked to a customer)
- **Store**: BusinessEntityID, Name (if the person is a store contact)
- **BusinessEntityContact**: PersonID, BusinessEntityID, ContactTypeID
- **Vendor**: BusinessEntityID (if the person is a vendor contact)

**Why this matters:**
- A single person can be an Employee + SalesPerson + Store Contact simultaneously.
- This is a very common "who is this person?" query in real systems.

**X3 – Get All Contacts for a Store or Vendor**

**Core Required Fields:**
- **Store** or **Vendor**: BusinessEntityID, Name
- **BusinessEntityContact**: BusinessEntityID, PersonID, ContactTypeID
- **Person**: FirstName, LastName, PersonType
- **ContactType**: Name
- **PersonPhone** + **EmailAddress** (primary contact methods for each person)

**Common Use Case:**
- "Show me all purchasing contacts for Vendor X" or "Show me the account team for Store Y"

---

### 5.7 Further Field-Level Specifications

#### Sales Domain

**S4 – SalesPerson Performance Dashboard**

**Core Required Fields:**
- **SalesPerson**: BusinessEntityID, TerritoryID, SalesQuota, Bonus, CommissionPct, SalesYTD, SalesLastYear
- **SalesOrderHeader**: SalesPersonID, OrderDate, SubTotal, TotalDue, Status (for recent period)
- **Person**: FirstName, LastName
- **SalesTerritory**: Name

**Typical Aggregations:**
- YTD / Period sales vs quota
- Number of orders in last 30/90 days
- Average order value

**S7 – Rich Customer 360 View**

**Core Required Fields:**
- **Customer**: CustomerID, PersonID, StoreID, TerritoryID, AccountNumber
- **Person** (if Individual): FirstName, LastName, Demographics (XML)
- **Store** (if B2B): Name, Demographics (XML)
- **Address** (via BusinessEntityAddress): Primary ship-to and bill-to addresses
- **SalesOrderHeader** (recent): Last 5–10 orders with OrderDate, TotalDue, Status
- **SalesPerson** + **Person**: Account owner name

**S9 – Update Order Status / Fulfillment (Write)**

**Core Fields Updated:**
- **SalesOrderHeader**: Status, ShipDate, CarrierTrackingNumber (sometimes), Comment
- **SalesOrderDetail** (multiple rows possible): CarrierTrackingNumber

**Related Reads Often Needed:**
- Current Status and ShipDate before update
- Related Customer and SalesPerson for notifications

#### Human Resources Domain

**H8 – Find Employees by Attributes**

**Core Required Fields:**
- **Employee**: BusinessEntityID, JobTitle, HireDate, OrganizationNode, SalariedFlag
- **Person**: FirstName, LastName
- **EmployeeDepartmentHistory** (current): DepartmentID
- **Department**: Name

**Common Filters:**
- JobTitle (partial match)
- HireDate range
- DepartmentID
- Manager (via OrganizationNode)

**H9 – Employee + Direct Reports + Manager Context**

**Core Required Fields:**
- **Employee** (target): BusinessEntityID, JobTitle, OrganizationNode
- **Person** (target + manager + reports)
- Manager via upward traversal (similar to H1)
- Direct reports via downward traversal (similar to H2)

#### Production Domain

**P2 – Where-Used / Component Usage Analysis**

**Core Required Fields:**
- **BillOfMaterials**: ComponentID, ProductAssemblyID, PerAssemblyQty, StartDate, EndDate, BOMLevel
- **Product** (both the component and the assemblies): Name, ProductNumber, StandardCost

**Key Filter:** Effective date check (same as P1)

**P7 – Product + Full Specifications**

**Core Required Fields:**
- **Product**: Most columns (Name, ProductNumber, Color, Size, Weight, DaysToManufacture, ProductLine, Class, Style, etc.)
- **ProductModel**: Name, CatalogDescription (XML), Instructions (XML)
- **ProductSubcategory** + **ProductCategory**: Names
- **ProductDescription**: Description (multi-culture)
- **ProductPhoto** / **ProductProductPhoto**: Thumbnail and large photo references

**P8 – Low Stock / Reorder Alerts**

**Core Required Fields:**
- **ProductInventory**: ProductID, LocationID, Quantity
- **Product**: Name, ProductNumber, SafetyStockLevel, ReorderPoint, StandardCost
- **Location**: Name

#### Cross-Cutting Domain

**X4 – Customer 360 via Person (Individual Customers)**

**Core Required Fields:**
- **Person**: BusinessEntityID, Demographics (XML), AdditionalContactInfo (XML)
- **Customer**: CustomerID, TerritoryID
- **Address** + **PersonPhone** + **EmailAddress** (full contact profile)
- **SalesOrderHeader** (recent): Recent orders summary

**X6 – Search People by Name or Contact Info**

**Core Required Fields (for result list):**
- **Person**: BusinessEntityID, PersonType, FirstName, LastName
- **EmailAddress** or **PersonPhone** (the matched contact method)
- **Employee** / **SalesPerson** / **Customer** links (to show roles)

**Search Sources:**
- Name (First + Last)
- EmailAddress
- PhoneNumber

---

### 5.8 Final Batch – Remaining High-Value Patterns with Field Specifications

#### Sales Domain

**S5 – Orders by Sales Territory**

**Core Required Fields:**
- **SalesOrderHeader**: SalesOrderID, OrderDate, Status, TotalDue, SalesPersonID, TerritoryID, CustomerID
- **SalesTerritory**: Name, CountryRegionCode
- **SalesPerson** + **Person**: Sales rep name
- **Customer** + **Person** / **Store**: Customer name

**Common Filters:**
- TerritoryID + date range
- Often aggregated (count, sum TotalDue) by salesperson within the territory

**S11 – Recent Orders for a SalesPerson**

**Core Required Fields:**
- **SalesOrderHeader**: SalesOrderID, OrderDate, Status, TotalDue, CustomerID
- **Customer** + **Person** / **Store**: Customer name for display
- **SalesPerson**: BusinessEntityID (filter)

**Typical Use:**
- "Show my orders from the last 7 / 30 days"
- Sorted by OrderDate DESC, limited to recent records

**S12 – Get Order by SalesOrderNumber (Human-Readable Lookup)**

**Core Required Fields:**
- **SalesOrderHeader**: SalesOrderID, SalesOrderNumber (computed column), plus all fields needed for S1 if full details are shown

**Note:** This is mostly a convenience lookup that then usually loads the full order details (S1).

#### Human Resources Domain

**H5 – Update Employee Personal / Hire / Login Information (Write)**

**Core Fields Updated:**
- **Employee**: HireDate, SalariedFlag, VacationHours, SickLeaveHours, LoginID (in some cases)
- **Person**: Title, FirstName, MiddleName, LastName, Suffix, EmailPromotion, Demographics

**Related Reads:**
- Current values before update
- Often requires checking manager or HR permissions

#### Production Domain

**P9 – Bill of Materials with Full Cost Roll-up**

**Core Required Fields:**
- Same as P1 (BillOfMaterials + Product)
- Additional: StandardCost from Product at each level for cost roll-up calculations

**P10 – Work Order Routing / Manufacturing Steps**

**Core Required Fields:**
- **WorkOrder**: WorkOrderID, ProductID, OrderQty, StartDate, DueDate
- **WorkOrderRouting**: OperationSequence, LocationID, ScheduledStartDate, ScheduledEndDate, ActualStartDate, ActualEndDate, PlannedCost, ActualCost
- **Location**: Name

**P11 – Product Reviews**

**Core Required Fields:**
- **ProductReview**: ProductID, ReviewerName, ReviewDate, EmailAddress, Rating, Comments
- **Product**: Name (for context)

#### Cross-Cutting Domain

**X5 – Address Lookup / Validation with Geographic Hierarchy**

**Core Required Fields:**
- **Address**: AddressLine1, AddressLine2, City, StateProvinceID, PostalCode, SpatialLocation (if used)
- **StateProvince**: StateProvinceCode, Name, CountryRegionCode, TerritoryID
- **CountryRegion**: Name

**Common Use Cases:**
- Address autocomplete / validation during checkout or data entry
- Reporting by state/country

**X7 – Person + Credit Cards on File**

**Core Required Fields:**
- **PersonCreditCard**: BusinessEntityID, CreditCardID
- **CreditCard**: CardType, CardNumber (masked in practice), ExpMonth, ExpYear

**Note:** This is a sensitive data pattern — usually only last 4 digits are exposed.

**X8 – Get Person Demographics (for Individuals)**

**Core Required Fields:**
- **Person**: BusinessEntityID, Demographics (XML column containing survey data such as marital status, education, home ownership, number of children, etc.)

**Note:** The Demographics column is XML and is frequently used for marketing segmentation and analytics.

---

**Note:** This should cover the large majority of the distinct, high-value patterns from the catalog. The Access Pattern Catalog is now very detailed.

Would you like to:
- Do one last pass on anything we missed, or
- Move on to starting the DynamoDB modeling work (Entity Chart + initial single-table designs)?