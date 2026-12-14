-- Execute after 03-roles.sql. Discarded version numbers cannot be reused.
CREATE OR ALTER TRIGGER dbo.cs_discard_guard ON dbo.cs_version AFTER UPDATE AS
BEGIN
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.cs_config_audit a
 ON i.Org=a.Org AND i.Product=a.Product AND i.Ver=a.Ver WHERE a.EventKind='Discard')
 THROW 51004,'Draft has been discarded',1;
END
GO
GRANT INSERT ON dbo.cs_source_api TO cs_editor;
GO
