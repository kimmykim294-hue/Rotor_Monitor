using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Data;

public sealed class RotorMonitorDbContext(DbContextOptions<RotorMonitorDbContext> options) : DbContext(options)
{
    public DbSet<WorkOrderGroup> WorkOrderGroups => Set<WorkOrderGroup>();
    public DbSet<WorkOrderGroupMachine> WorkOrderGroupMachines => Set<WorkOrderGroupMachine>();
    public DbSet<ProductionResultEvent> ProductionResultEvents => Set<ProductionResultEvent>();
    public DbSet<BalanceResultDetail> BalanceResultDetails => Set<BalanceResultDetail>();
    public DbSet<SerialLatestResult> SerialLatestResults => Set<SerialLatestResult>();
    public DbSet<WorkOrder> WorkOrders => Set<WorkOrder>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<MachineState> MachineStates => Set<MachineState>();
    public DbSet<MachineProcessState> MachineProcessStates => Set<MachineProcessState>();
    public DbSet<MachineProcessChange> MachineProcessChanges => Set<MachineProcessChange>();
    public DbSet<MachineStatusEvent> MachineStatusEvents => Set<MachineStatusEvent>();
    public DbSet<ProductionDailySummary> ProductionDailySummaries => Set<ProductionDailySummary>();
    public DbSet<ProductionHourlySummary> ProductionHourlySummaries => Set<ProductionHourlySummary>();
    public DbSet<WorkOrderShiftSummary> WorkOrderShiftSummaries => Set<WorkOrderShiftSummary>();
    public DbSet<MachineProductionRun> MachineProductionRuns => Set<MachineProductionRun>();
    public DbSet<MachineProductionRunOperator> MachineProductionRunOperators => Set<MachineProductionRunOperator>();
    public DbSet<MachineActivityEvent> MachineActivityEvents => Set<MachineActivityEvent>();
    public DbSet<WorkOrderProductionScope> WorkOrderProductionScopes => Set<WorkOrderProductionScope>();
    public DbSet<WorkOrderProcessSummary> WorkOrderProcessSummaries => Set<WorkOrderProcessSummary>();
    public DbSet<ProductionIssue> ProductionIssues => Set<ProductionIssue>();
    public DbSet<ProductionIssueAction> ProductionIssueActions => Set<ProductionIssueAction>();
    public DbSet<MesSessionLease> MesSessionLeases => Set<MesSessionLease>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MachineProcessState>(entity =>
        {
            entity.ToTable("machine_process_states");
            entity.HasKey(x => new { x.MachineId, x.ProcessType });
        });
        modelBuilder.Entity<MachineProcessChange>(entity =>
        {
            entity.ToTable("machine_process_changes");
            entity.HasIndex(x => new { x.MachineId, x.ChangedAt });
        });
        modelBuilder.Entity<WorkOrderGroup>(entity =>
        {
            entity.ToTable("work_order_groups");
            entity.HasKey(x => new { x.WorkOrder, x.ProcessType, x.GroupName });
            entity.HasIndex(x => x.MesAttemptedAt);
        });
        modelBuilder.Entity<WorkOrderGroupMachine>(entity =>
        {
            entity.ToTable("work_order_group_machines");
            entity.HasKey(x => new { x.WorkOrder, x.ProcessType, x.GroupName, x.MachineId });
        });
        modelBuilder.Entity<MachineStatusEvent>(entity =>
        {
            entity.ToTable("machine_status_events");
            entity.Property(x => x.Status).HasMaxLength(20).HasDefaultValue(MachineStatus.Calculate);
            entity.Property(x => x.MachineId).HasMaxLength(100);
            entity.Property(x => x.Message).HasMaxLength(1000);
            entity.HasIndex(x => new { x.MachineId, x.Status, x.OccurredAt }).IsUnique();
        });
        modelBuilder.Entity<ProductionResultEvent>(entity =>
        {
            entity.ToTable("production_result_events");
            entity.HasIndex(x => x.EventId).IsUnique();
            entity.HasIndex(x => new { x.MachineId, x.SourceLogId }).IsUnique()
                .HasFilter("\"SourceLogId\" IS NOT NULL");
            entity.HasIndex(x => new { x.ProcessType, x.OperationCode, x.WorkOrder, x.SerialNumber, x.AttemptNo }).IsUnique();
            entity.HasIndex(x => new { x.ProcessType, x.ResultAt });
            entity.HasIndex(x => new { x.WorkOrder, x.ResultAt });
            entity.HasIndex(x => new { x.MachineId, x.ResultAt });
            entity.HasIndex(x => new { x.WorkOrder, x.ProcessType, x.ResultAt, x.Id });
            entity.HasIndex(x => new { x.MachineId, x.ResultAt, x.Id });
            entity.HasIndex(x => x.ResultAt);
            entity.HasIndex(x => new { x.Result, x.ResultAt });
            entity.HasIndex(x => new { x.Shift, x.ResultAt });
            entity.HasIndex(x => x.SerialNumber);
            entity.HasIndex(x => new { x.Disposition, x.ReceivedAt });
            entity.Property(x => x.Disposition).HasMaxLength(40).HasDefaultValue("PRODUCTION");
            entity.Property(x => x.PartNo).HasMaxLength(100);
            entity.Property(x => x.PartName).HasMaxLength(300);
            entity.Property(x => x.JigIdsJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<BalanceResultDetail>(entity =>
        {
            entity.ToTable("balance_result_details");
            entity.HasKey(x => x.ProductionResultEventId);
            entity.Property(x => x.P1Mass).HasColumnName("P1_mass");
            entity.Property(x => x.P1Phase).HasColumnName("P1_Phase");
            entity.Property(x => x.P2Mass).HasColumnName("P2_mass");
            entity.Property(x => x.P2Phase).HasColumnName("P2_Phase");
            entity.Property(x => x.StMass).HasColumnName("ST_mass");
            entity.Property(x => x.StPhase).HasColumnName("ST_Phase");
            entity.Property(x => x.Vib1).HasColumnName("Vib1");
            entity.Property(x => x.VibP1).HasColumnName("Vib_p1");
            entity.Property(x => x.Vib2).HasColumnName("Vib2");
            entity.Property(x => x.VibP2).HasColumnName("Vib_p2");
            entity.Property(x => x.RpmRef).HasColumnName("RPM_Ref");
            entity.Property(x => x.RpmMax).HasColumnName("RPM_Max");
            entity.Property(x => x.RpmMin).HasColumnName("RPM_Min");
            entity.HasOne(x => x.ProductionResultEvent).WithOne(x => x.BalanceDetails)
                .HasForeignKey<BalanceResultDetail>(x => x.ProductionResultEventId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SerialLatestResult>(entity =>
        {
            entity.ToTable("serial_latest_results");
            entity.HasIndex(x => new { x.ProcessType, x.OperationCode, x.WorkOrder, x.SerialNumber }).IsUnique();
            entity.HasIndex(x => new { x.MachineId, x.ResultAt });
        });

        modelBuilder.Entity<WorkOrder>(entity =>
        {
            entity.ToTable("work_orders");
            entity.HasIndex(x => x.WorkOrderNumber).IsUnique();
            entity.HasIndex(x => new { x.Status, x.PurgeAfter });
        });

        modelBuilder.Entity<MesSessionLease>(entity =>
        {
            entity.ToTable("mes_session_leases");
            entity.Property(x => x.SessionKeyHash).HasMaxLength(64);
            entity.Property(x => x.EmployeeId).HasMaxLength(100);
            entity.Property(x => x.Plant).HasMaxLength(50);
            entity.HasIndex(x => x.SessionKeyHash).IsUnique();
            entity.HasIndex(x => new { x.ExpiresAt, x.RevokedAt });
        });

        modelBuilder.Entity<MachineState>(entity =>
        {
            entity.ToTable("machine_states");
            entity.HasIndex(x => x.MachineId).IsUnique();
            entity.HasIndex(x => new { x.CurrentWorkOrder, x.MachineId });
        });

        modelBuilder.Entity<Machine>(entity =>
        {
            entity.ToTable("machines");
            entity.Property(x => x.DeviceName).HasMaxLength(100);
            entity.Property(x => x.Location).HasMaxLength(300);
            entity.Property(x => x.ProcessType).HasMaxLength(50).HasDefaultValue(ProductionProcesses.ActiveBalance);
            entity.HasIndex(x => x.MachineId).IsUnique();
            entity.HasIndex(x => new { x.ProcessType, x.MachineId });
            entity.HasIndex(x => new { x.IsActive, x.GroupName, x.LineName });
        });

        modelBuilder.Entity<ProductionDailySummary>(entity =>
        {
            entity.ToTable("production_daily_summaries");
            entity.Property(x => x.ProductionDate).HasColumnType("date");
            entity.HasIndex(x => new { x.ProductionDate, x.MachineId, x.WorkOrder, x.ProcessType, x.OperationCode }).IsUnique();
            entity.HasIndex(x => x.ProductionDate);
        });

        modelBuilder.Entity<ProductionHourlySummary>(entity =>
        {
            entity.ToTable("production_hourly_summaries");
            entity.HasIndex(x => new { x.BucketStart, x.MachineId, x.WorkOrder, x.ProcessType, x.OperationCode }).IsUnique();
            entity.HasIndex(x => x.BucketStart);
            entity.HasIndex(x => new { x.MachineId, x.BucketStart });
        });

        modelBuilder.Entity<WorkOrderShiftSummary>(entity =>
        {
            entity.ToTable("work_order_shift_summaries");
            entity.HasIndex(x => new { x.WorkOrder, x.Shift }).IsUnique();
            entity.HasIndex(x => x.WorkOrder);
        });

        modelBuilder.Entity<MachineProductionRun>(entity =>
        {
            entity.ToTable("machine_production_runs");
            entity.HasIndex(x => new { x.MachineId, x.StartedAt });
            entity.HasIndex(x => new { x.MachineId, x.EndedAt });
        });

        modelBuilder.Entity<MachineProductionRunOperator>(entity =>
        {
            entity.ToTable("machine_production_run_operators");
            entity.HasIndex(x => new { x.MachineProductionRunId, x.OperatorId }).IsUnique();
            entity.HasOne<MachineProductionRun>().WithMany()
                .HasForeignKey(x => x.MachineProductionRunId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MachineActivityEvent>(entity =>
        {
            entity.ToTable("machine_activity_events");
            entity.HasIndex(x => new { x.SourceResultEventId, x.EventType }).IsUnique();
            entity.HasIndex(x => new { x.MachineId, x.OccurredAt, x.Id });
        });

        modelBuilder.Entity<WorkOrderProductionScope>(entity =>
        {
            entity.ToTable("work_order_production_scopes");
            entity.HasIndex(x => new { x.WorkOrder, x.GroupName, x.StationName, x.LineName, x.MachineId }).IsUnique();
            entity.HasIndex(x => new { x.WorkOrder, x.FirstResultAt, x.LastResultAt });
        });

        modelBuilder.Entity<WorkOrderProcessSummary>(entity =>
        {
            entity.ToTable("work_order_process_summaries");
            entity.Property(x => x.CompletionSource).HasMaxLength(40);
            entity.Property(x => x.CompletedBy).HasMaxLength(200);
            entity.Property(x => x.CompletionNote).HasMaxLength(1000);
            entity.Property(x => x.MesGroupName).HasMaxLength(100);
            entity.Property(x => x.MesSyncError).HasMaxLength(1000);
            entity.HasIndex(x => new { x.WorkOrder, x.ProcessType, x.OperationCode }).IsUnique();
            entity.HasIndex(x => new { x.Status, x.PurgeAfter });
            entity.HasIndex(x => new { x.ProcessType, x.LastResultAt });
        });

        modelBuilder.Entity<ProductionIssue>(entity =>
        {
            entity.ToTable("production_issues");
            entity.HasIndex(x => x.ActiveKey).IsUnique();
            entity.HasIndex(x => new { x.Status, x.LastSeenAt });
            entity.HasIndex(x => new { x.MachineId, x.LastSeenAt });
            entity.Property(x => x.ActiveKey).HasMaxLength(350);
            entity.Property(x => x.MachineId).HasMaxLength(100);
            entity.Property(x => x.WorkOrder).HasMaxLength(100);
            entity.Property(x => x.Category).HasMaxLength(40);
            entity.Property(x => x.Status).HasMaxLength(20);
            entity.Property(x => x.LastSerialNumber).HasMaxLength(200);
            entity.Property(x => x.LastFailureCode).HasMaxLength(200);
            entity.Property(x => x.LastFailureMessage).HasMaxLength(4000);
        });

        modelBuilder.Entity<ProductionIssueAction>(entity =>
        {
            entity.ToTable("production_issue_actions");
            entity.HasIndex(x => new { x.ProductionIssueId, x.At });
            entity.HasOne<ProductionIssue>().WithMany().HasForeignKey(x => x.ProductionIssueId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(x => x.Action).HasMaxLength(40);
            entity.Property(x => x.Actor).HasMaxLength(150);
            entity.Property(x => x.WorkOrder).HasMaxLength(100);
            entity.Property(x => x.Note).HasMaxLength(1000);
        });
    }
}
