// Public build without Oracle Connector/NET. Local .clg logging remains available.
namespace DataStructures.Database
{
    public sealed class RunlogDatabaseHandler
    {
        public RunlogDatabaseHandler(RunLogDatabaseSettings settings)
        {
            throw new RunLogDatabaseException("MySQL export requires a build with Connector/NET. Check the local run log.");
        }
        public void addRunLog(string path, RunLog log) { throw new System.NotSupportedException(); }
        public void closeConnection() {}
    }
}
