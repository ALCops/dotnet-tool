codeunit 50101 "Consumer Mgt."
{
    procedure AssignFieldOfDependency()
    var
        DependencyTable: Record "Dependency Table";
        DependencyMgt: Codeunit "Dependency Mgt.";
    begin
        DependencyTable.Description := DependencyMgt.GetDescription();
    end;

    procedure AssignFieldOfOwnTable()
    var
        ConsumerTable: Record "Consumer Table";
    begin
        ConsumerTable.Description := 'Own';
    end;
}
