using Grpc.Core;
using RideDispatch.Grpc;

namespace Dispatch.GrpcService.Services;

/// <summary>
/// Dịch vụ gRPC nội bộ xử lý ghép tài xế và ước tính cước phí / thời gian di chuyển.
/// </summary>
public sealed class DispatchGrpcService : DispatchService.DispatchServiceBase
{
    public override Task<MatchDriverReply> MatchDriver(
        MatchDriverRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.TripId) ||
            string.IsNullOrWhiteSpace(request.PickupLocation) ||
            string.IsNullOrWhiteSpace(request.DropoffLocation))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Thieu trip_id, diem don hoac diem den."));
        }

        if (request.AvailableDrivers.Count == 0)
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                "Hien khong co tai xe kha dung."));
        }

        var selected = request.AvailableDrivers[0];
        var (_, estimatedFareVnd, etaMinutes) = CalculateQuote(
            request.PickupLocation,
            request.DropoffLocation);

        return Task.FromResult(new MatchDriverReply
        {
            TripId = request.TripId,
            DriverId = selected.DriverId,
            DriverName = selected.FullName,
            LicensePlate = selected.LicensePlate,
            EstimatedFareVnd = estimatedFareVnd,
            EtaMinutes = etaMinutes,
            Dispatcher = "Dispatch.GrpcService"
        });
    }

    public override Task<EstimateTripReply> EstimateTrip(
        EstimateTripRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.PickupLocation) ||
            string.IsNullOrWhiteSpace(request.DropoffLocation))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Diem don va diem den khong duoc de trong."));
        }

        var (distanceKm, estimatedFareVnd, etaMinutes) = CalculateQuote(
            request.PickupLocation,
            request.DropoffLocation);

        return Task.FromResult(new EstimateTripReply
        {
            DistanceKm = distanceKm,
            EstimatedFareVnd = estimatedFareVnd,
            EtaMinutes = etaMinutes,
            Estimator = "Dispatch.GrpcService"
        });
    }

    private static (double DistanceKm, int EstimatedFareVnd, int EtaMinutes) CalculateQuote(
        string pickupLocation,
        string dropoffLocation)
    {
        var routeSeed = pickupLocation.Trim().Length + dropoffLocation.Trim().Length;
        var distanceKm = Math.Round(2.0 + (routeSeed % 12) * 0.7, 1);
        var estimatedFareVnd = 12000 + (int)(distanceKm * 11000);
        var etaMinutes = Math.Max(3, (int)Math.Ceiling(distanceKm * 2.2));
        return (distanceKm, estimatedFareVnd, etaMinutes);
    }
}
