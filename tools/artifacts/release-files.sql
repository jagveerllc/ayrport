-- Binary content, user identifiers and credentials never enter this report.
COPY (
  SELECT r."StorageKey", f."Path", f."Bytes", f."Sha256"
  FROM "WorkReleases" r JOIN "ReleaseFiles" f ON r."Id" = f."ReleaseId"
  WHERE r."IsValidated"
  ORDER BY r."StorageKey", f."Path"
) TO STDOUT WITH CSV;
