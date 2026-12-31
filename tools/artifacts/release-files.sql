-- Every file of every version, and the file that its maker uploaded. No contents, user IDs or credentials are in it.
COPY (
  SELECT r."StorageKey", f."Path", f."Bytes", f."Sha256"
  FROM "WorkReleases" r JOIN "ReleaseFiles" f ON r."Id" = f."ReleaseId"
  WHERE r."IsValidated"
  UNION ALL
  SELECT "StorageKey", CASE WHEN "SourceBytes" > 0 THEN '__ayr/source.ayr' ELSE '__ayr/work.ayr' END,
         CASE WHEN "SourceBytes" > 0 THEN "SourceBytes" ELSE "PackageBytes" END, "Sha256"
  FROM "WorkReleases" WHERE "IsValidated"
  ORDER BY 1, 2
) TO STDOUT WITH CSV;
