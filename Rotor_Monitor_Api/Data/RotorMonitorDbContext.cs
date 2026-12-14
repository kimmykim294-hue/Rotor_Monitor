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
    public DbSet<OperatorHourlySummary> OperatorHourlySummaries => Set<OperatorHourlySummary>();
    public DbSet<MachineProductionRun> MachineProductionRuns => Set<MachineProductionRun>();
    public DbSet<MachineProductionRunOperator> MachineProductionRunOperators => Set<MachineProductionRunOperator>();
    public DbSet<MachineActivityEvent> MachineActivityEvents => Set<MachineActivityEvent>();
    public DbSet<WorkOrderProductionScope> WorkOrderProductionScopes => Set<WorkOrderProductionScope>();
    public DbSet<WorkOrderProcessSummary> WorkOrderProcessSummaries => Set<WorkOrderProcessSummary>();
    public DbSet<ProductionIssue> ProductionIssues => Set<ProductionIssue>();
    public DbSet<ProductionIssueAction> ProductionIssueActions => Set<ProductionIssueAction>();
    public DbSet<MesSessionLease> MesSessionLeases => Set<MesSessionLease>();
    public DbSet<ModelProfile> ModelProfiles => Set<ModelProfile>();
    public DbSet<ModelProfileRoute> ModelProfileRoutes => Set<ModelProfileRoute>();
    public DbSet<MesGroupCatalog> MesGroupCatalog => Set<MesGroupCatalog>();
    public DbSet<PlanningSchedule> PlanningSchedules => Set<PlanningSchedule>();
    public DbSet<PlanningScheduleReceipt> PlanningScheduleReceipts => Set<PlanningScheduleReceipt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PlanningScheduleReceipt>(entity =>
        {
            entity.ToTable("planning_schedule_receipts");
            entity.HasKey(x => x.SourceScheduleId);
            entity.Property(x => x.SourceScheduleId).ValueGeneratedNever();
            entity.Property(x => x.WorkOrderNumber).HasMaxLength(100);
            entity.Property(x => x.RevisionFingerprint).HasMaxLength(32);
            entity.HasIndex(x => x.WorkOrderNumber).IsUnique();
            entity.HasIndex(x => x.WorkOrderRefId);
            entity.HasIndex(x => x.PurgeAfter);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId)
                .OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<PlanningSchedule>(entity =>
        {
            entity.ToTable("planning_schedules");
            entity.Property(x => x.ScheduleNo).HasMaxLength(100);
            entity.Property(x => x.SourceType).HasMaxLength(30);
            entity.Property(x => x.WorkOrderNumber).HasMaxLength(100);
            entity.Property(x => x.Model).HasMaxLength(200);
            entity.Property(x => x.LineCode).HasMaxLength(100);
            entity.Property(x => x.PreparationStatus).HasMaxLength(30);
            entity.Property(x => x.RouteCode).HasMaxLength(100);
            entity.Property(x => x.LastError).HasMaxLength(2000);
            entity.HasIndex(x => x.SourceScheduleId).IsUnique();
            entity.HasIndex(x => x.WorkOrderRefId).IsUnique();
            entity.HasIndex(x => x.WorkOrderNumber).IsUnique();
            entity.HasIndex(x => new { x.DpsStartDate, x.LineCode });
            entity.HasIndex(x => new { x.PreparationStatus, x.NextRetryAt });
            entity.HasIndex(x => x.ExpiredAt);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ModelProfile>(entity =>
        {
            entity.ToTable("model_profiles");
            entity.Property(x => x.ModelName).HasMaxLength(200);
            entity.Property(x => x.ModelDescription).HasMaxLength(500);
            entity.Property(x => x.ProcessType).HasMaxLength(50);
            entity.Property(x => x.Status).HasConversion<ModelProfileStatusValueConverter>();
            entity.Property(x => x.SourceType).HasConversion<ModelProfileSourceValueConverter>();
            entity.Property(x => x.SourceWorkOrderFallback).HasMaxLength(100).HasColumnName("SourceWorkOrder");
            entity.Property(x => x.SourceWorkOrderId).HasColumnName("source_work_order_id").ValueGeneratedOnAddOrUpdate();
            entity.HasOne(x => x.SourceOrder).WithMany().HasForeignKey(x => x.SourceWorkOrderId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("model_profiles_source_work_order_id_fkey");
            entity.Navigation(x => x.SourceOrder).AutoInclude();
            entity.HasIndex(x => x.SourceWorkOrderId).HasDatabaseName("ix_model_profiles_source_work_order");
            entity.Property(x => x.CreatedBy).HasMaxLength(200);
            entity.Property(x => x.ConfirmedBy).HasMaxLength(200);
            entity.HasIndex(x => new { x.ModelName, x.ProcessType }).IsUnique();
            entity.HasIndex(x => x.Status);
        });
        modelBuilder.Entity<MesGroupCatalog>(entity =>
        {
            entity.ToTable("mes_group_catalog");
            entity.Property(x => x.GroupName).HasMaxLength(100);
            entity.Property(x => x.Status).HasConversion<MesGroupStatusValueConverter>();
            entity.Property(x => x.UpdatedBy).HasMaxLength(200);
            entity.HasIndex(x => x.GroupName).IsUnique();
            entity.HasIndex(x => new { x.Status, x.ProcessType });
        });
        modelBuilder.Entity<ModelProfileRoute>(entity =>
        {
            entity.ToTable("model_profile_routes");
            entity.Property(x => x.GroupNameFallback).HasMaxLength(100).HasColumnName("GroupName");
            entity.Property(x => x.MesGroupId).HasColumnName("mes_group_id").ValueGeneratedOnAddOrUpdate();
            entity.HasOne(x => x.MesGroup).WithMany().HasForeignKey(x => x.MesGroupId)
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("model_profile_routes_mes_group_id_fkey");
            entity.Navigation(x => x.MesGroup).AutoInclude();
            entity.HasIndex(x => x.MesGroupId).HasDatabaseName("ix_model_profile_routes_mes_group");
            entity.Property(x => x.RouteCode).HasMaxLength(100);
            entity.Property(x => x.RouteName).HasMaxLength(300);
            entity.Property(x => x.PartNoCondition).HasMaxLength(100);
            entity.Property(x => x.PartNameCondition).HasMaxLength(300);
            entity.HasIndex(x => new { x.ModelProfileId, x.GroupNameFallback, x.RouteCode, x.LineName, x.PartNoCondition })
                .HasDatabaseName("ux_rotor_part_route").IsUnique().HasFilter("mes_group_id IS NULL");
            entity.HasIndex(x => new { x.ModelProfileId, x.MesGroupId, x.RouteCode, x.LineName, x.PartNoCondition })
                .HasDatabaseName("ux_rotor_part_route_group_id").IsUnique().HasFilter("mes_group_id IS NOT NULL");
            entity.HasOne(x => x.ModelProfile).WithMany(x => x.Routes)
                .HasForeignKey(x => x.ModelProfileId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MachineProcessState>(entity =>
        {
            entity.ToTable("machine_process_states");
            entity.HasKey(x => new { x.MachineRefId, x.ProcessType });
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.CurrentWorkOrderRecord).WithMany().HasForeignKey(x => x.CurrentWorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<MachineProcessChange>(entity =>
        {
            entity.ToTable("machine_process_changes");
            entity.HasIndex(x => new { x.MachineRefId, x.ChangedAt });
            entity.HasIndex(x => x.ChangedAt);
            entity.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WorkOrderGroup>(entity =>
        {
            entity.ToTable("work_order_groups");
            entity.HasKey(x => new { x.WorkOrderRefId, x.ProcessType, x.GroupName });
            entity.HasIndex(x => x.MesAttemptedAt);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WorkOrderGroupMachine>(entity =>
        {
            entity.ToTable("work_order_group_machines");
            entity.HasKey(x => new { x.WorkOrderRefId, x.ProcessType, x.GroupName, x.MachineRefId });
            entity.HasIndex(x => new { x.WorkOrderRefId, x.MachineRefId, x.ProcessType });
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductionResultEvent>().WithMany().HasForeignKey(x => x.LastEventRefId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<MachineStatusEvent>(entity =>
        {
            entity.ToTable("machine_status_events");
            entity.Property(x => x.Status).HasConversion<MachineStatusValueConverter>().HasDefaultValue(MachineStatus.Calculate);
            entity.Property(x => x.Message).HasMaxLength(1000);
            entity.HasIndex(x => new { x.MachineRefId, x.Status, x.OccurredAt }).IsUnique();
            entity.HasIndex(x => x.OccurredAt);
            entity.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ProductionResultEvent>(entity =>
        {
            entity.ToTable("production_result_events");
            entity.HasIndex(x => x.EventId).IsUnique();
            entity.HasIndex(x => new { x.MachineRefId, x.ResultAt, x.Id }).HasFilter("\"Disposition\" = 1");
            entity.HasIndex(x => new { x.WorkOrderRefId, x.ProcessType, x.ResultAt, x.Id }).HasFilter("\"Disposition\" = 1");
            entity.HasIndex(x => new { x.ProcessType, x.WorkOrderRefId, x.SerialNumber, x.AttemptNo }).IsUnique();
            entity.HasIndex(x => new { x.ProcessType, x.ResultAt }).HasFilter("\"Disposition\" = 1");
            entity.HasIndex(x => new { x.WorkOrderRefId, x.ResultAt });
            entity.HasIndex(x => new { x.Disposition, x.ResultAt, x.Id })
                .HasDatabaseName("ix_production_results_page").HasFilter("\"Disposition\" = 1");
            entity.HasIndex(x => new { x.Result, x.ResultAt }).HasFilter("\"Disposition\" = 1");
            entity.HasIndex(x => new { x.Shift, x.ResultAt }).HasFilter("\"Disposition\" = 1");
            entity.HasIndex(x => x.SerialNumber);
            entity.HasIndex(x => new { x.Disposition, x.ReceivedAt });
            entity.Property(x => x.Disposition).HasConversion<ResultDispositionValueConverter>().HasDefaultValue("PRODUCTION");
            entity.Property(x => x.Result).HasConversion<ProductionResultValueConverter>();
            entity.Property(x => x.Shift).HasConversion<ProductionShiftValueConverter>();
            entity.Property(x => x.PartNo).HasMaxLength(100);
            entity.Property(x => x.PartName).HasMaxLength(300);
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId)
                .OnDelete(DeleteBehavior.Restrict);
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
            entity.HasIndex(x => new { x.ProcessType, x.WorkOrderRefId, x.SerialNumber }).IsUnique();
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.ProductionResultEvent).WithMany()
                .HasForeignKey(x => x.ProductionResultEventId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WorkOrder>(entity =>
        {
            entity.ToTable("work_orders");
            entity.HasIndex(x => x.WorkOrderNumber).IsUnique();
            entity.HasIndex(x => new { x.Status, x.PurgeAfter });
            entity.HasIndex(x => new { x.Status, x.CompletedAt });
            entity.Property(x => x.Status).HasConversion<WorkOrderStatusValueConverter>();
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
            entity.HasKey(x => x.MachineRefId);

            entity.Property(x => x.Status).HasConversion<MachineStatusValueConverter>();
            entity.HasIndex(x => new { x.CurrentWorkOrderRefId, x.MachineRefId });
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.CurrentWorkOrderRecord).WithMany().HasForeignKey(x => x.CurrentWorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Machine>(entity =>
        {
            entity.ToTable("machines");
            entity.Property(x => x.DeviceName).HasMaxLength(100);
            entity.Property(x => x.MachineVersion).HasMaxLength(100);
            entity.Property(x => x.Location).HasMaxLength(300);
            entity.Property(x => x.RegistrationSource).HasConversion<RegistrationSourceValueConverter>();
            entity.Property(x => x.ProcessType).HasMaxLength(50).HasDefaultValue(ProductionProcesses.ActiveBalance);
            entity.HasIndex(x => x.MachineId).IsUnique();
            entity.HasIndex(x => new { x.ProcessType, x.MachineId });
            entity.HasIndex(x => new { x.IsActive, x.ProcessType });
        });

        modelBuilder.Entity<ProductionDailySummary>(entity =>
        {
            entity.ToTable("production_daily_summaries");
            entity.Property(x => x.ProductionDate).HasColumnType("date");
            entity.HasIndex(x => new { x.ProductionDate, x.MachineRefId, x.WorkOrderRefId, x.ProcessType }).IsUnique();
            entity.HasIndex(x => x.ProductionDate);
            entity.HasIndex(x => new { x.MachineRefId, x.WorkOrderRefId, x.ProductionDate });
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductionHourlySummary>(entity =>
        {
            entity.ToTable("production_hourly_summaries");
            entity.HasIndex(x => new { x.BucketStart, x.MachineRefId, x.WorkOrderRefId, x.ProcessType }).IsUnique();
            entity.HasIndex(x => x.BucketStart);
            entity.HasIndex(x => new { x.MachineRefId, x.BucketStart });
            entity.HasIndex(x => new { x.MachineRefId, x.WorkOrderRefId, x.BucketStart });
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OperatorHourlySummary>(entity =>
        {
            entity.ToTable("operator_hourly_summaries");
            entity.Property(x => x.OperatorId).HasMaxLength(100);
            entity.HasIndex(x => new { x.BucketStart, x.OperatorId, x.MachineRefId, x.WorkOrderRefId, x.ProcessType })
                .IsUnique().HasDatabaseName("IX_operator_hourly_summaries_Bucket_Operator_Machine_WO_Process");
            entity.HasIndex(x => new { x.ProcessType, x.BucketStart, x.OperatorId })
                .HasDatabaseName("IX_operator_hourly_summaries_Process_Bucket_Operator");
            entity.HasIndex(x => new { x.OperatorId, x.ProcessType, x.BucketStart })
                .HasDatabaseName("IX_operator_hourly_summaries_Operator_Process_Bucket");
            entity.HasIndex(x => new { x.WorkOrderRefId, x.ProcessType, x.BucketStart })
                .HasDatabaseName("IX_operator_hourly_summaries_WO_Process_Bucket");
            entity.HasIndex(x => new { x.MachineRefId, x.BucketStart })
                .HasDatabaseName("IX_operator_hourly_summaries_Machine_Bucket");
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MachineProductionRun>(entity =>
        {
            entity.ToTable("machine_production_runs");
            entity.HasIndex(x => new { x.MachineRefId, x.ProcessType, x.StartedAt });
            entity.HasIndex(x => new { x.MachineRefId, x.ProcessType, x.EndedAt });
            entity.HasIndex(x => new { x.MachineRefId, x.WorkOrderRefId, x.ProcessType, x.StartedAt });
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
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
            entity.Property(x => x.EventType).HasConversion<ActivityEventTypeValueConverter>();
            entity.HasIndex(x => new { x.SourceResultEventId, x.EventType }).IsUnique();
            entity.HasIndex(x => new { x.MachineRefId, x.OccurredAt, x.Id });
            entity.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkOrder>().WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkOrder>().WithMany().HasForeignKey(x => x.PreviousWorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductionResultEvent>().WithMany().HasForeignKey(x => x.SourceResultEventRefId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<WorkOrderProductionScope>(entity =>
        {
            entity.ToTable("work_order_production_scopes");
            entity.HasIndex(x => new { x.WorkOrderRefId, x.GroupName, x.StationName, x.LineName, x.MachineRefId }).IsUnique();
            entity.HasIndex(x => new { x.WorkOrderRefId, x.FirstResultAt, x.LastResultAt });
            entity.HasIndex(x => new { x.WorkOrderRefId, x.MachineRefId, x.FirstResultAt, x.LastResultAt });
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WorkOrderProcessSummary>(entity =>
        {
            entity.ToTable("work_order_process_summaries");
            entity.HasIndex(x => new { x.Status, x.CompletedAt });
            entity.Property(x => x.CompletionSource).HasConversion<CompletionSourceValueConverter>();
            entity.Property(x => x.CompletedBy).HasMaxLength(200);
            entity.Property(x => x.CompletionNote).HasMaxLength(1000);
            entity.Property(x => x.Status).HasConversion<WorkOrderStatusValueConverter>();
            entity.HasIndex(x => new { x.WorkOrderRefId, x.ProcessType }).IsUnique();
            entity.HasOne(x => x.WorkOrderRecord).WithMany().HasForeignKey(x => x.WorkOrderRefId)
                .OnDelete(DeleteBehavior.Restrict);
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
            entity.Property(x => x.Category).HasConversion<IssueCategoryValueConverter>();
            entity.Property(x => x.Status).HasConversion<IssueStatusValueConverter>();
            entity.Property(x => x.LastSerialNumber).HasMaxLength(200);
            entity.Property(x => x.LastFailureCode).HasMaxLength(200);
            entity.Property(x => x.LastFailureMessage).HasMaxLength(4000);
            entity.HasIndex(x => new { x.MachineRefId, x.WorkOrderRefId, x.LastSeenAt });
            entity.HasOne<Machine>().WithMany().HasForeignKey(x => x.MachineRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkOrder>().WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkOrder>().WithMany().HasForeignKey(x => x.CorrectionWorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductionResultEvent>().WithMany().HasForeignKey(x => x.LastEventRefId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne<ProductionResultEvent>().WithMany().HasForeignKey(x => x.CorrectionEventRefId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ProductionIssueAction>(entity =>
        {
            entity.ToTable("production_issue_actions");
            entity.HasIndex(x => new { x.ProductionIssueId, x.At });
            entity.HasOne<ProductionIssue>().WithMany().HasForeignKey(x => x.ProductionIssueId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.Property(x => x.Action).HasConversion<IssueActionValueConverter>();
            entity.Property(x => x.Actor).HasMaxLength(150);
            entity.Property(x => x.WorkOrder).HasMaxLength(100);
            entity.Property(x => x.Note).HasMaxLength(1000);
            entity.HasOne<WorkOrder>().WithMany().HasForeignKey(x => x.WorkOrderRefId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ProductionResultEvent>().WithMany().HasForeignKey(x => x.EventRefId).OnDelete(DeleteBehavior.SetNull);
        });

        // ProcessType is a stable two-value dimension. Keep strings in the domain/API while
        // storing a compact, indexed smallint consistently in every relational projection.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var processType = entityType.FindProperty("ProcessType");
            if (processType?.ClrType == typeof(string))
                processType.SetValueConverter(new ProductionProcessValueConverter());

            var previousProcessType = entityType.FindProperty("PreviousProcessType");
            if (previousProcessType?.ClrType == typeof(string))
                previousProcessType.SetValueConverter(new ProductionProcessValueConverter());

            foreach (var property in entityType.GetProperties().Where(property =>
                         property.ClrType == typeof(decimal) || property.ClrType == typeof(decimal?)))
            {
                property.SetPrecision(18);
                property.SetScale(6);
            }
        }
    }
}
