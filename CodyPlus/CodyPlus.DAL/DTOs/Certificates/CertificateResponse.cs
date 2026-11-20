namespace CodyPlus.DAL.DTOs.Certificates;

public sealed class CertificateResponse
{
    public bool IsEligible { get; init; }
    public string StudentName { get; init; } = string.Empty;
}
