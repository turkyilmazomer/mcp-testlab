-- Database options (DATABASE-DESIGN §3). Run once, by a DBA, with no other connections to the database.
-- Replace [Sentinel] with the database name.
IF (SELECT is_read_committed_snapshot_on FROM sys.databases WHERE name = DB_NAME()) = 0
BEGIN
    DECLARE @sql nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE';
    EXEC (@sql);
END;
IF (SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()) < 160
BEGIN
    DECLARE @level nvarchar(400) = N'ALTER DATABASE ' + QUOTENAME(DB_NAME()) + N' SET COMPATIBILITY_LEVEL = 160';
    EXEC (@level);
END;
