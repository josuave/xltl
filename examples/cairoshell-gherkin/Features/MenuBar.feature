Feature: Cairo menu bar

  Background:
    Given Cairo is running

  Scenario: Places menu lists the user folders
    When I open the Places menu
    Then I should see "Documents"
    And I should see "Downloads"
    And I should see "Pictures"
    And I should see "This PC"
    And I should see "Recycle Bin"

  Scenario: About Cairo shows the version and closes with OK
    When I open About Cairo
    Then the About dialog shows a version
    When I close the About dialog
    Then the About dialog is gone
