using Dapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace AmaanParkingSystem.Controllers
{
    // One row of the Parking Bay Allocation grid (one parking bay, and the card that holds it, if any)
    public class PbaRow
    {
        public string SiteId { get; set; } = "";
        public string SiteName { get; set; } = "";
        public string ZoneId { get; set; } = "";
        public string ZoneName { get; set; } = "";
        public string ParkingNo { get; set; } = "";
        public string Status { get; set; } = "";          // ALLOTTED / VACANT / NOT_IN_LAYOUT
        public string CardNo { get; set; } = "";
        public string CardName { get; set; } = "";
        public string CardType { get; set; } = "";
        public string CardStatus { get; set; } = "";
        public string CompanyName { get; set; } = "";
        public string SubCompanyName { get; set; } = "";
        public string PlateNo { get; set; } = "";
        public string OwnerName { get; set; } = "";
        public string OwnerContact { get; set; } = "";
    }

    // One zone from the zones master (listed even when it has no bays yet)
    public class PbaZoneRow
    {
        public string SiteName { get; set; } = "";
        public string ZoneName { get; set; } = "";
    }

    public class PbaPageVm
    {
        public List<PbaRow> Rows { get; set; } = new List<PbaRow>();
        public List<PbaZoneRow> Zones { get; set; } = new List<PbaZoneRow>();
        public string SyncedOn { get; set; } = "";
        public string Error { get; set; } = "";
    }

    // Shows which parking bay is allotted to whom, grouped Site > Zone > Company.
    // Data comes from the new table tbl_32_parking_bay_allotments, which is
    // rebuilt from db_tbl_11_cards_allocated + db_tbl_31_Parking_layout (+ zones / sites).
    public class ParkingBayAllocationController : BaseController
    {
        private const string PbaTable = "[AMAAN_PMS].[dbo].[tbl_32_parking_bay_allotments]";
        private const string PbaCardsTable = "[AMAAN_PMS].[dbo].[db_tbl_11_cards_allocated]";
        private const string PbaLayoutTable = "[AMAAN_PMS].[dbo].[db_tbl_31_Parking_layout]";
        private const string PbaZonesTable = "[AMAAN_PMS].[dbo].[db_tbl_04_zones]";
        private const string PbaSitesTable = "[AMAAN_PMS].[dbo].[db_tbl_03_site_masters]";

        private void PbaEnsureTable(SqlConnection conn)
        {
            conn.Execute($@"
                IF OBJECT_ID(N'{PbaTable}', N'U') IS NULL
                BEGIN
                    CREATE TABLE {PbaTable}
                    (
                        id                INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                        site_id           NVARCHAR(50)  NULL,
                        site_name         NVARCHAR(200) NULL,
                        zone_id           NVARCHAR(50)  NULL,
                        zone_name         NVARCHAR(200) NULL,
                        parking_no        NVARCHAR(100) NOT NULL,
                        allotment_status  NVARCHAR(20)  NOT NULL,
                        card_id           NVARCHAR(50)  NULL,
                        cardno            NVARCHAR(100) NULL,
                        cardname          NVARCHAR(200) NULL,
                        card_type         NVARCHAR(100) NULL,
                        card_status       NVARCHAR(50)  NULL,
                        company_id        NVARCHAR(50)  NULL,
                        company_name      NVARCHAR(200) NULL,
                        sub_co_id         NVARCHAR(50)  NULL,
                        sub_co_name       NVARCHAR(200) NULL,
                        car_plate_no      NVARCHAR(100) NULL,
                        car_owner_name    NVARCHAR(200) NULL,
                        car_owner_contact NVARCHAR(100) NULL,
                        synced_on         DATETIME      NOT NULL DEFAULT GETDATE()
                    );
                    CREATE INDEX IX_tbl_32_zone_parking ON {PbaTable} (zone_id, parking_no);
                END");
        }

        // Full refresh of the allotment table from the live card + layout tables.
        // Runs in one transaction, so readers never see a half-filled table.
        private void PbaSync(SqlConnection conn)
        {
            PbaEnsureTable(conn);

            if (conn.State != System.Data.ConnectionState.Open) conn.Open();
            using var tran = conn.BeginTransaction();

            conn.Execute($"DELETE FROM {PbaTable} WITH (TABLOCKX)", transaction: tran);

            // 1) Every bay in the parking layout, with its zone, site and (if any) the card that holds it
            conn.Execute($@"
                INSERT INTO {PbaTable}
                    (site_id, site_name, zone_id, zone_name, parking_no, allotment_status,
                     card_id, cardno, cardname, card_type, card_status,
                     company_id, company_name, sub_co_id, sub_co_name,
                     car_plate_no, car_owner_name, car_owner_contact, synced_on)
                SELECT
                    st.site_id, st.site_name, zn.zone_id, zn.zone_name,
                    LTRIM(RTRIM(CAST(p.parking_no AS NVARCHAR(100)))),
                    CASE WHEN c.id IS NULL THEN 'VACANT' ELSE 'ALLOTTED' END,
                    CAST(c.id AS NVARCHAR(50)), CAST(c.cardno AS NVARCHAR(100)), CAST(c.cardname AS NVARCHAR(200)),
                    CAST(c.card_type AS NVARCHAR(100)), CAST(c.status AS NVARCHAR(50)),
                    CAST(c.car_parkers_company_id AS NVARCHAR(50)), CAST(c.car_parkers_company_name AS NVARCHAR(200)),
                    CAST(c.car_parkers_sub_co_id AS NVARCHAR(50)), CAST(c.car_parkers_sub_co_name AS NVARCHAR(200)),
                    CAST(c.car_plate_no AS NVARCHAR(100)), CAST(c.car_owner_name AS NVARCHAR(200)),
                    CAST(c.car_owner_contact_no AS NVARCHAR(100)),
                    GETDATE()
                FROM {PbaLayoutTable} p
                OUTER APPLY (
                    SELECT TOP 1
                        CAST(z.site_id AS NVARCHAR(50)) AS site_id,
                        CAST(z.zone_id AS NVARCHAR(50)) AS zone_id,
                        CAST(z.zone_name AS NVARCHAR(200)) AS zone_name
                    FROM {PbaZonesTable} z
                    WHERE CAST(z.zone_id AS NVARCHAR(100)) = CAST(p.zone_id AS NVARCHAR(100))
                ) zn
                OUTER APPLY (
                    SELECT TOP 1
                        CAST(s.site_id AS NVARCHAR(50)) AS site_id,
                        CAST(s.site_name AS NVARCHAR(200)) AS site_name
                    FROM {PbaSitesTable} s
                    WHERE CAST(s.site_id AS NVARCHAR(100)) = CAST(zn.site_id AS NVARCHAR(100))
                       OR CAST(s.customer_id AS NVARCHAR(100)) = CAST(p.customer_id AS NVARCHAR(100))
                    ORDER BY CASE WHEN CAST(s.site_id AS NVARCHAR(100)) = CAST(zn.site_id AS NVARCHAR(100)) THEN 0 ELSE 1 END
                ) st
                LEFT JOIN {PbaCardsTable} c
                    ON c.parking_no IS NOT NULL
                   AND LTRIM(RTRIM(CAST(c.parking_no AS NVARCHAR(100)))) = LTRIM(RTRIM(CAST(p.parking_no AS NVARCHAR(100))))
                WHERE ISNULL(LTRIM(RTRIM(CAST(p.parking_no AS NVARCHAR(100)))), '') <> ''", transaction: tran);

            // 2) Cards holding a parking number that does not exist in the parking layout
            conn.Execute($@"
                INSERT INTO {PbaTable}
                    (site_id, site_name, zone_id, zone_name, parking_no, allotment_status,
                     card_id, cardno, cardname, card_type, card_status,
                     company_id, company_name, sub_co_id, sub_co_name,
                     car_plate_no, car_owner_name, car_owner_contact, synced_on)
                SELECT
                    NULL, NULL, NULL, NULL,
                    LTRIM(RTRIM(CAST(c.parking_no AS NVARCHAR(100)))),
                    'NOT_IN_LAYOUT',
                    CAST(c.id AS NVARCHAR(50)), CAST(c.cardno AS NVARCHAR(100)), CAST(c.cardname AS NVARCHAR(200)),
                    CAST(c.card_type AS NVARCHAR(100)), CAST(c.status AS NVARCHAR(50)),
                    CAST(c.car_parkers_company_id AS NVARCHAR(50)), CAST(c.car_parkers_company_name AS NVARCHAR(200)),
                    CAST(c.car_parkers_sub_co_id AS NVARCHAR(50)), CAST(c.car_parkers_sub_co_name AS NVARCHAR(200)),
                    CAST(c.car_plate_no AS NVARCHAR(100)), CAST(c.car_owner_name AS NVARCHAR(200)),
                    CAST(c.car_owner_contact_no AS NVARCHAR(100)),
                    GETDATE()
                FROM {PbaCardsTable} c
                WHERE ISNULL(LTRIM(RTRIM(CAST(c.parking_no AS NVARCHAR(100)))), '') <> ''
                  AND NOT EXISTS (
                        SELECT 1 FROM {PbaLayoutTable} p
                        WHERE LTRIM(RTRIM(CAST(p.parking_no AS NVARCHAR(100)))) = LTRIM(RTRIM(CAST(c.parking_no AS NVARCHAR(100)))))", transaction: tran);

            tran.Commit();
        }

        private List<PbaRow> PbaRead(SqlConnection conn, out string syncedOn)
        {
            var rows = conn.Query<PbaRow>($@"
                SELECT
                    ISNULL(site_id, '')           AS SiteId,
                    ISNULL(site_name, '')         AS SiteName,
                    ISNULL(zone_id, '')           AS ZoneId,
                    ISNULL(zone_name, '')         AS ZoneName,
                    ISNULL(parking_no, '')        AS ParkingNo,
                    ISNULL(allotment_status, '')  AS Status,
                    ISNULL(cardno, '')            AS CardNo,
                    ISNULL(cardname, '')          AS CardName,
                    ISNULL(card_type, '')         AS CardType,
                    ISNULL(card_status, '')       AS CardStatus,
                    ISNULL(company_name, '')      AS CompanyName,
                    ISNULL(sub_co_name, '')       AS SubCompanyName,
                    ISNULL(car_plate_no, '')      AS PlateNo,
                    ISNULL(car_owner_name, '')    AS OwnerName,
                    ISNULL(car_owner_contact, '') AS OwnerContact
                FROM {PbaTable}
                ORDER BY site_name, zone_name, LEN(parking_no), parking_no").ToList();

            syncedOn = conn.ExecuteScalar<string>(
                $"SELECT CONVERT(NVARCHAR(30), MAX(synced_on), 120) FROM {PbaTable}") ?? "";
            return rows;
        }

        // All zones from the zones master, so zones without bays (e.g. VIP) still appear in the tree
        private List<PbaZoneRow> PbaReadZones(SqlConnection conn)
        {
            return conn.Query<PbaZoneRow>($@"
                SELECT
                    ISNULL(st.site_name, ISNULL((SELECT TOP 1 CAST(s2.site_name AS NVARCHAR(200)) FROM {PbaSitesTable} s2 ORDER BY s2.id), '')) AS SiteName,
                    ISNULL(CAST(z.zone_name AS NVARCHAR(200)), '') AS ZoneName
                FROM {PbaZonesTable} z
                OUTER APPLY (
                    SELECT TOP 1 CAST(s.site_name AS NVARCHAR(200)) AS site_name
                    FROM {PbaSitesTable} s
                    WHERE CAST(s.site_id AS NVARCHAR(100)) = CAST(z.site_id AS NVARCHAR(100))
                ) st
                WHERE ISNULL(LTRIM(RTRIM(CAST(z.zone_name AS NVARCHAR(200)))), '') <> ''").ToList();
        }

        [HttpGet]
        public IActionResult Index()
        {
            var vm = new PbaPageVm();
            using var conn = new SqlConnection(GetDynamicConnectionString());

            try
            {
                PbaSync(conn);
            }
            catch (Exception ex)
            {
                vm.Error = "Could not refresh the allotment table: " + ex.Message;
            }

            try
            {
                string syncedOn;
                vm.Rows = PbaRead(conn, out syncedOn);
                vm.SyncedOn = syncedOn;
            }
            catch (Exception ex)
            {
                if (string.IsNullOrEmpty(vm.Error)) vm.Error = ex.Message;
            }

            try
            {
                vm.Zones = PbaReadZones(conn);
            }
            catch
            {
                // zone list is only a convenience; the grid still works without it
            }

            return View("~/Views/ParkingBayAllocation/Index.cshtml", vm);
        }

        [HttpPost]
        public IActionResult Refresh()
        {
            try
            {
                using var conn = new SqlConnection(GetDynamicConnectionString());
                PbaSync(conn);
                return Json(new { success = true });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
    }
}