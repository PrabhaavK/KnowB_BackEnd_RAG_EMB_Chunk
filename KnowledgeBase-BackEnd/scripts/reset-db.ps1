# Drops the local KnowledgeBase database so the next API start recreates and reseeds it.
sqlcmd -S "(LocalDB)\MSSQLLocalDB" -Q "IF DB_ID('KnowledgeBase') IS NOT NULL BEGIN ALTER DATABASE [KnowledgeBase] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [KnowledgeBase]; END"
Write-Host "KnowledgeBase database dropped." -ForegroundColor Yellow
