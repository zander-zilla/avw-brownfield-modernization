namespace AvwDataLoader.Models;

public class JobCandidate
{
    public int JobCandidateID { get; set; }
    public int? BusinessEntityID { get; set; }
    public string? Resume { get; set; }
    public DateTime ModifiedDate { get; set; }
}
