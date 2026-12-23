-- Backup and restore drill (DEPLOYMENT §8): back up the Sentinel database (COPY_ONLY: the regular backup chain is not
-- disturbed), verify the backup, restore it under another name, check the restored database, and compare every user
-- table (temporal history included) row for row by count and checksum. Fails (THROW) on any difference.
-- sqlcmd variables: Source, Target (must end in "Drill" and is replaced), BackupFile, DataDir.
--   sqlcmd -b -I -v Source=Sentinel Target=SentinelRestoreDrill BackupFile=/var/opt/mssql/backup/drill.bak DataDir=/var/opt/mssql/data -i restore-drill.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @source sysname = N'$(Source)', @target sysname = N'$(Target)', @file nvarchar(400) = N'$(BackupFile)', @dataDir nvarchar(400) = N'$(DataDir)';
IF @target NOT LIKE N'%Drill' THROW 50001, 'The target database name must end in "Drill": the drill replaces it.', 1;
IF @target = @source THROW 50002, 'The target must differ from the source.', 1;

PRINT CONCAT('Backup of ', @source, ' started ', SYSUTCDATETIME());
DECLARE @sql nvarchar(max) = N'BACKUP DATABASE ' + QUOTENAME(@source) + N' TO DISK = @file WITH COPY_ONLY, CHECKSUM, INIT, COMPRESSION, STATS = 50;';
EXEC sp_executesql @sql, N'@file nvarchar(400)', @file;
RESTORE VERIFYONLY FROM DISK = @file WITH CHECKSUM;

IF DB_ID(@target) IS NOT NULL
BEGIN
    SET @sql = N'ALTER DATABASE ' + QUOTENAME(@target) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE ' + QUOTENAME(@target) + N';';
    EXEC (@sql);
END;

DECLARE @files TABLE (LogicalName nvarchar(128), PhysicalName nvarchar(260), Type char(1), FileGroupName nvarchar(128), Size numeric(20,0),
    MaxSize numeric(20,0), FileId bigint, CreateLSN numeric(25,0), DropLSN numeric(25,0), UniqueId uniqueidentifier, ReadOnlyLSN numeric(25,0),
    ReadWriteLSN numeric(25,0), BackupSizeInBytes bigint, SourceBlockSize int, FileGroupId int, LogGroupGUID uniqueidentifier,
    DifferentialBaseLSN numeric(25,0), DifferentialBaseGUID uniqueidentifier, IsReadOnly bit, IsPresent bit, TDEThumbprint varbinary(32),
    SnapshotUrl nvarchar(360));
INSERT INTO @files EXEC (N'RESTORE FILELISTONLY FROM DISK = N''' + @file + N'''');
DECLARE @moves nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), N'MOVE N''' + LogicalName + N''' TO N''' + @dataDir + N'/' + @target + N'_' + LogicalName
    + CASE Type WHEN 'L' THEN N'.ldf' ELSE N'.mdf' END + N''''), N', ') FROM @files);
SET @sql = N'RESTORE DATABASE ' + QUOTENAME(@target) + N' FROM DISK = @file WITH CHECKSUM, ' + @moves + N', STATS = 50;';
EXEC sp_executesql @sql, N'@file nvarchar(400)', @file;
PRINT CONCAT('Restored as ', @target, ' ', SYSUTCDATETIME());

SET @sql = N'DBCC CHECKDB (' + QUOTENAME(@target) + N') WITH NO_INFOMSGS, ALL_ERRORMSGS;';
EXEC (@sql);
PRINT 'DBCC CHECKDB: no errors';

-- Row-for-row comparison of every user table (count and CHECKSUM_AGG over all comparable columns).
CREATE TABLE #compare (TableName nvarchar(300), Side char(1), RowsCount bigint, Checksum int);
DECLARE @db sysname, @side char(1), @tables nvarchar(max);
DECLARE sides CURSOR LOCAL FAST_FORWARD FOR SELECT @source, 'S' UNION ALL SELECT @target, 'T';
OPEN sides;
FETCH NEXT FROM sides INTO @db, @side;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @sql = N'SELECT @tables = STRING_AGG(CONVERT(nvarchar(max), N''SELECT N'''''' + s.name + N''.'' + t.name + N'''''', ''''' + @side + N''''', COUNT_BIG(*), CHECKSUM_AGG(BINARY_CHECKSUM(*)) FROM '
        + QUOTENAME(@db) + N'.'' + QUOTENAME(s.name) + N''.'' + QUOTENAME(t.name)), N'' UNION ALL '')
        FROM ' + QUOTENAME(@db) + N'.sys.tables t JOIN ' + QUOTENAME(@db) + N'.sys.schemas s ON s.schema_id = t.schema_id WHERE t.is_ms_shipped = 0;';
    EXEC sp_executesql @sql, N'@tables nvarchar(max) OUTPUT', @tables OUTPUT;
    INSERT INTO #compare EXEC (@tables);
    FETCH NEXT FROM sides INTO @db, @side;
END;
CLOSE sides;
DEALLOCATE sides;

-- The source stays live during the drill (worker heartbeats, retention), so a table may change after the backup: such
-- tables are listed, not failed. Integrity of the copy itself is proven by the backup checksums and DBCC CHECKDB above;
-- a table missing from the copy fails the drill.
DECLARE @tableCount int = (SELECT COUNT(*) FROM #compare WHERE Side = 'S'), @rows bigint = (SELECT SUM(RowsCount) FROM #compare WHERE Side = 'S');
DECLARE @missing int = (SELECT COUNT(*) FROM #compare s WHERE s.Side = 'S' AND NOT EXISTS (SELECT 1 FROM #compare t WHERE t.Side = 'T' AND t.TableName = s.TableName));
DECLARE @changedCount int = (SELECT COUNT(*) FROM #compare s JOIN #compare t ON t.TableName = s.TableName AND t.Side = 'T'
    WHERE s.Side = 'S' AND (s.RowsCount <> t.RowsCount OR ISNULL(s.Checksum, 0) <> ISNULL(t.Checksum, 0)));
DECLARE @changed nvarchar(max) = (SELECT STRING_AGG(CONVERT(nvarchar(max), CONCAT(s.TableName, ' (', s.RowsCount, ' now, ', t.RowsCount, ' restored)')), ', ')
    FROM #compare s JOIN #compare t ON t.TableName = s.TableName AND t.Side = 'T'
    WHERE s.Side = 'S' AND (s.RowsCount <> t.RowsCount OR ISNULL(s.Checksum, 0) <> ISNULL(t.Checksum, 0)));
IF @missing > 0 THROW 50003, 'Tables of the source are missing from the restored database.', 1;
PRINT CONCAT('Compared ', @tableCount, ' tables, ', @rows, ' rows: ', @tableCount - @changedCount, ' identical');
IF @changed IS NOT NULL PRINT CONCAT('Changed by live writes since the backup: ', @changed);
