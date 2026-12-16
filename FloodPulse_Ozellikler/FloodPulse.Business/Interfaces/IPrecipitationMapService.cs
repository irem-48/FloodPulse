using FloodPulse.Business.Common;
using FloodPulse.Entities.DTOs;

namespace FloodPulse.Business.Interfaces;

public interface IPrecipitationMapService
{
    Task<ServiceResult<PrecipitationMapDto>> GetAsync(CancellationToken ct = default);
}
