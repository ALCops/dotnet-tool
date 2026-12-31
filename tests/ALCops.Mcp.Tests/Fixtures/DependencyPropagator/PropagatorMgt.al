codeunit 50300 "Propagator Mgt."
{
    procedure GetDescriptionOfDependency(): Text[100]
    var
        DependencyMgt: Codeunit "Dependency Mgt.";
    begin
        exit(DependencyMgt.GetDescription());
    end;
}
