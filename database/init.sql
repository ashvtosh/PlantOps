-- Idempotent local database bootstrap. Application tables arrive with EF migrations.
IF DB_ID(N'PlantOps') IS NULL
BEGIN
    CREATE DATABASE [PlantOps];
END;
GO
USE [PlantOps];
GO
SELECT DB_NAME() AS DatabaseName,
       CONVERT(nvarchar(128), SERVERPROPERTY('Edition')) AS Edition;
GO
